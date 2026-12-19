// Staff Required 缺人停工 —— 城市天际线1 mod（为本机 1.21.2-f5 写）
//
// 0.2.0（2026-12-19）设计：
//   「员工得真的到了楼里才能干活」。交通不好、没公交，员工路上走得慢，到岗的人少，楼就开不了工。
//   所有有岗位的建筑（服务、产业区、商业、工业、办公）用同一套标准；没有岗位的设施（排水口、风车等）不管。
//   每种建筑类型可以单独勾选。
// 有效人手（三种口径）：
//   在编            = 在编人数 / 岗位数
//   到岗（绝对）    = 此刻在楼里的人数 / 岗位数（原版作息本来就只有一部分人在楼里，会大面积停工，不推荐）
//   到岗（对比全城）= 在编率 × min(1, 这栋楼的到岗率 / 全城平均到岗率)   ← 推荐：扣掉原版作息的影响，只惩罚「员工来不了」
// 有效人手 < 停工线 → 停工（服务建筑产出为 0；商业/工业/办公产能降到 1）；停工线～满效线之间按比例降效。
// 通勤时间：员工从出门（在路上且目的地是本楼）到进楼的时长，按楼滑动平均，只用于显示和日志。
// 依赖：Harmony（CitiesHarmony）。只用 Prefix/Postfix/Finalizer，不改 IL。
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Xml.Serialization;
using CitiesHarmony.API;
using ColossalFramework;
using ColossalFramework.IO;
using ColossalFramework.Math;
using ColossalFramework.UI;
using HarmonyLib;
using ICities;
using UnityEngine;

namespace StaffRequired
{
    // 设置页控件（2026-12-19）：原版滑块标签宽度很窄，长文字会换行压到滑块上（用户截图「挤到一起了」）。
    // 统一：标签只放「（」之前的短标题 + 当前值，括号里的说明放鼠标悬停提示；标签不换行；下拉框加宽。
    static class UIx
    {
        static void Split(string s, out string main, out string tip)
        {
            int i = s.IndexOf('（'); if (i < 0) i = s.IndexOf('(');
            if (i > 0) { main = s.Substring(0, i).TrimEnd(); tip = s.Substring(i).Trim('（', '）', '(', ')', ' '); } else { main = s; tip = ""; }
        }
        static void Wide(UILabel l) { if (l == null) return; l.wordWrap = false; l.autoSize = true; }
        public static object Slider(UIHelperBase g, string label, float min, float max, float step, float val, OnValueChanged cb)
        {
            string main, tip; Split(label, out main, out tip);
            string fmt = step < 0.1f ? "0.00" : step < 1f ? "0.0" : "0";
            UILabel lbl = null;
            var sl = g.AddSlider(main, min, max, step, val, v => { cb(v); if (lbl != null) lbl.text = main + "　【" + v.ToString(fmt) + "】"; }) as UISlider;
            if (sl != null)
            {
                sl.tooltip = tip.Length > 0 ? tip : main;
                lbl = sl.parent != null ? sl.parent.Find<UILabel>("Label") : null;
                if (lbl != null) { Wide(lbl); lbl.text = main + "　【" + val.ToString(fmt) + "】"; lbl.tooltip = sl.tooltip; }
            }
            return sl;
        }
        public static object Check(UIHelperBase g, string label, bool val, OnCheckChanged cb)
        {
            string main, tip; Split(label, out main, out tip);
            var c = g.AddCheckbox(main, val, cb) as UICheckBox;
            if (c != null) { if (tip.Length > 0) c.tooltip = tip; Wide(c.label); }
            return c;
        }
        public static object Drop(UIHelperBase g, string label, string[] opts, int sel, OnDropdownSelectionChanged cb)
        {
            var d = g.AddDropdown(label, opts, sel, cb) as UIDropDown;
            if (d != null) { d.width = 560f; d.listWidth = 560; }
            return d;
        }
    }

    public class Mod : IUserMod
    {
        public string Name => "Staff Required 缺人停工 0.3.2";
        public string Description => "员工到不了岗，楼就开不了工：交通差、没公交，工厂和服务都会受影响。所有有岗位的建筑同一套标准，按类型可选。";

        public void OnEnabled() { Settings.Load(); HarmonyHelper.DoOnHarmonyReady(Patcher.PatchAll); }
        public void OnDisabled() { if (HarmonyHelper.IsHarmonyInstalled) Patcher.UnpatchAll(); }

        public void OnSettingsUI(UIHelperBase helper)
        {
            var s = Settings.I;
            var g = helper.AddGroup("缺人停工 设置（改完即时生效）");
            UIx.Drop(g, "员工怎么算", new[] { "在编：招到人就算", "到岗·绝对：此刻在楼里才算", "到岗·对比全城平均：来不了才扣（推荐）" },
                Mathf.Clamp(s.Mode, 0, 2), i => { s.Mode = i; Settings.Save(); });
            UIx.Slider(g, "停工线：有效人手低于 %（0 = 永不停工；建议先 0 再逐步调高）", 0f, 90f, 1f, s.StopBelowPercent, v => { s.StopBelowPercent = v; Settings.Save(); });
            UIx.Slider(g, "全城平均到岗率低于 % 时暂停扣分（说明是作息或步速等全局问题，不是哪栋楼交通差；默认 15）", 0f, 50f, 1f, s.MinCityAtt, v => { s.MinCityAtt = v; Settings.Save(); });
            UIx.Slider(g, "到岗容差 %（本楼平滑到岗率不低于全城平均的这个比例就不扣；默认 60，越低越宽松）", 10f, 100f, 5f, s.AttTolerance, v => { s.AttTolerance = v; Settings.Save(); });
            UIx.Slider(g, "到岗率平滑 %（每次采样占多少权重；越小越稳，避免小楼人数一跳一跳）", 5f, 100f, 5f, s.AttSmooth, v => { s.AttSmooth = v; Settings.Save(); });
            UIx.Check(g, "只有通勤也比全城平均长才扣（确认是交通问题，不是作息碰巧）", s.RequireLongCommute, b => { s.RequireLongCommute = b; Settings.Save(); });
            UIx.Slider(g, "满效线：有效人手达到 % 才满效（默认 75）", 10f, 100f, 5f, s.FullAtPercent, v => { s.FullAtPercent = v; Settings.Save(); });
            UIx.Check(g, "停工时显示「缺工人」图标", s.ShowIcon, b => { s.ShowIcon = b; Settings.Save(); });
            var c = helper.AddGroup("哪些建筑适用（有岗位的都用同一套标准；没有岗位的设施不管）");
            for (int i = 0; i < Cats.Names.Length; i++)
            {
                int k = i;
                UIx.Check(c, Cats.Names[i], s.CatOn[i], b => { s.CatOn[k] = b; Settings.Save(); });
            }
            var tg = helper.AddGroup("公共交通");
            UIx.Check(tg, "线路一辆车都没有时，候车的人不再傻等（放弃坐车，原版会让他改走路或换方式）", s.GiveUpNoBus, b => { s.GiveUpNoBus = b; Settings.Save(); });
            UIx.Slider(tg, "线路没车持续多久才让人放弃（模拟帧，60≈1秒；免得刚发车时误判）", 60f, 3600f, 60f, s.NoBusFrames, v => { s.NoBusFrames = v; Settings.Save(); });
            var p = helper.AddGroup("员工面板（点开建筑时显示）");
            UIx.Check(p, "显示员工面板（服务建筑）", s.ShowPanel, b => { s.ShowPanel = b; Settings.Save(); });
            UIx.Check(p, "商业/工业/办公也显示（原版已有员工栏，这里多了到岗和通勤）", s.PanelPrivate, b => { s.PanelPrivate = b; Settings.Save(); });
            UIx.Check(p, "选中建筑时每 5 秒往日志写一行岗位诊断", s.LogSelected, b => { s.LogSelected = b; Settings.Save(); });
            UIx.Slider(p, "通勤超过多少秒算慢（常速下的真实秒数）", 10f, 600f, 5f, s.SlowSec, v => { s.SlowSec = v; Settings.Save(); });
            UIx.Slider(p, "建议骑自行车的距离上限（公里，家到单位直线）", 0.5f, 6f, 0.25f, s.BikeKm, v => { s.BikeKm = v; Settings.Save(); });
            UIx.Slider(p, "等车占通勤时间超过 % 就提示「班次不够」", 10f, 90f, 5f, s.WaitShare, v => { s.WaitShare = v; Settings.Save(); });
            p.AddButton("面板位置和大小复位", () => { s.PanelX = 360f; s.PanelY = 120f; s.PanelW = 380f; s.PanelH = 360f; s.TableX = 420f; s.TableY = 80f; s.TableW = 900f; s.TableH = 560f; s.PanelCollapsed = false; s.TableCollapsed = false; Settings.Save(); InspectorPanel.ResetPos(); });
            p.AddButton("恢复全部默认值", () => { Settings.I = new Settings(); Settings.Save(); Debug.Log("[StaffRequired] 已恢复默认值，重开设置页可看到新数值"); });
            p.AddButton("打开居民通勤表（Ctrl+Shift+C）", () => TablePanel.Toggle());
            p.AddButton("把当前统计写进日志", () => Debug.Log(Stats.Summary(true)));
            p.AddButton("把选中建筑所有员工的通勤写进日志", () => Debug.Log(Stats.CommuteDump()));
        }
    }

    public class Loading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode) { Stats.Reset(); Transit.Reset(); InspectorPanel.Create(); TablePanel.Create(); }
        public override void OnLevelUnloading() { InspectorPanel.Destroy(); TablePanel.Destroy(); Stats.Reset(); }
    }

    public class Settings
    {
        public int Mode = 2;
        public float StopBelowPercent = 25f, FullAtPercent = 75f;
        public bool ShowIcon = true, ShowPanel = true, PanelPrivate = false, LogSelected = true, PanelCollapsed = false;
        public float PanelX = 360f, PanelY = 120f, SlowSec = 60f, BikeKm = 2f, WaitShare = 40f, NoBusFrames = 600f;
        public bool GiveUpNoBus = true, RequireLongCommute = true, TableCollapsed = false;
        public float MinCityAtt = 15f, AttTolerance = 60f, AttSmooth = 15f, TableX = 420f, TableY = 80f, TableW = 900f, TableH = 560f, PanelW = 380f, PanelH = 360f;
        public bool[] CatOn = AllOn();
        public int SettingsVersion = 0;

        static bool[] AllOn() { var a = new bool[Cats.Names.Length]; for (int i = 0; i < a.Length; i++) a[i] = true; return a; }
        public static Settings I = new Settings();
        static string FilePath => Path.Combine(DataLocation.localApplicationData, "StaffRequired.xml");

        public static void Load()
        {
            string raw = "";
            try
            {
                if (File.Exists(FilePath))
                {
                    raw = File.ReadAllText(FilePath);
                    using (var r = new StringReader(raw)) I = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(r);
                }
            }
            catch (Exception e) { Debug.LogWarning("[StaffRequired] 读设置失败，用默认值: " + e.Message); I = new Settings(); }
            // 类型数量变了（新加了类型）：补齐，新类型默认开
            if (I.CatOn == null || I.CatOn.Length != Cats.Names.Length)
            {
                var n = AllOn(); if (I.CatOn != null) for (int i = 0; i < Math.Min(n.Length, I.CatOn.Length); i++) n[i] = I.CatOn[i];
                I.CatOn = n;
            }
            if (I.SettingsVersion < 2)
            {
                // 0.1.x → 0.2.0：旧的「到岗」勾选换成新的「到岗（对比全城平均）」；旧的四大类开关作废，所有类型默认都开（同一套标准）
                I.Mode = raw.Contains("<CountPresentOnly>true") ? 2 : raw.Contains("<CountPresentOnly>false") ? 0 : 2;
                I.CatOn = AllOn();
                I.SettingsVersion = 2;
                Debug.Log($"[StaffRequired] 设置迁移到 0.2.0：口径={I.Mode}，所有建筑类型启用；停工线保留 {I.StopBelowPercent}%");
                Save();
            }
        }

        public static void Save()
        {
            try { using (var w = new StreamWriter(FilePath)) new XmlSerializer(typeof(Settings)).Serialize(w, I); }
            catch (Exception e) { Debug.LogWarning("[StaffRequired] 存设置失败: " + e.Message); }
        }
    }

    // ---------------- 建筑类型 ----------------
    public static class Cats
    {
        public static readonly string[] Names = {
            "电力（电厂、太阳能、风电、水坝）", "供水排污", "供暖", "垃圾（填埋、焚化、回收）", "医疗（医院、诊所、托儿、养老、桑拿）", "殡葬",
            "消防（含直升机站）", "警察", "教育（学校、图书馆、校园）", "邮政", "道路维护与铲雪", "防灾（应急、避难所、预警）",
            "交通（车站、车库、货运、机场、收费站）", "产业区（产业 DLC）", "公园、地标、酒店及其他", "商业区", "工业区（含采掘）", "办公区" };
        public const int Other = 14, Commercial = 15, Industrial = 16, Office = 17;
        static readonly Dictionary<string, int> map = new Dictionary<string, int>();
        static readonly Dictionary<Type, int> cache = new Dictionary<Type, int>();
        static Cats()
        {
            void M(int c, params string[] ts) { foreach (var t in ts) map[t] = c; }
            M(0, "PowerPlantAI", "SolarPowerPlantAI", "WindTurbineAI", "DamPowerHouseAI");
            M(1, "WaterFacilityAI", "WaterCleanerAI");
            M(2, "HeatingPlantAI");
            M(3, "LandfillSiteAI");
            M(4, "HospitalAI", "MedicalCenterAI", "ChildcareAI", "EldercareAI", "SaunaAI");
            M(5, "CemeteryAI");
            M(6, "FireStationAI", "FirewatchTowerAI", "HelicopterDepotAI");
            M(7, "PoliceStationAI");
            M(8, "SchoolAI", "LibraryAI", "CampusBuildingAI", "MainCampusBuildingAI", "UniqueFacultyAI");
            M(9, "PostOfficeAI");
            M(10, "MaintenanceDepotAI", "SnowDumpAI");
            M(11, "DisasterResponseBuildingAI", "ShelterAI", "EarthquakeSensorAI", "TsunamiBuoyAI", "WeatherRadarAI", "RadioMastAI", "SpaceRadarAI", "DoomsdayVaultAI");
            M(12, "TransportStationAI", "CargoStationAI", "DepotAI", "TaxiStandAI", "CableCarStationAI", "TollBoothAI", "AirportBuildingAI", "AirportEntranceAI", "AirportGateAI", "AirportCargoGateAI", "AirportAuxBuildingAI", "InternationalTradeBuildingAI");
            M(13, "ExtractingFacilityAI", "ProcessingFacilityAI", "WarehouseAI", "MainIndustryBuildingAI", "UniqueFactoryAI", "FishingHarborAI", "FishFarmAI", "MarketAI");
            M(Commercial, "CommercialBuildingAI");
            M(Industrial, "IndustrialBuildingAI", "IndustrialExtractorAI");
            M(Office, "OfficeBuildingAI");
        }
        public static int Of(Type t)
        {
            int c;
            lock (cache)
            {
                if (cache.TryGetValue(t, out c)) return c;
                c = Other;
                for (var x = t; x != null && x != typeof(PlayerBuildingAI) && x != typeof(PrivateBuildingAI); x = x.BaseType)
                    if (map.TryGetValue(x.Name, out c)) break; else c = Other;
                cache[t] = c;
            }
            return c;
        }
        public static bool IsPrivate(int c) => c >= Commercial;
    }

    // ---------------- 补丁 ----------------
    static class Patcher
    {
        const string Id = "kiro.staffrequired";
        static bool patched;

        public static void PatchAll()
        {
            if (patched) return;
            var h = new Harmony(Id);
            int ok = 0, fail = 0;
            HarmonyMethod HM(string n) => new HarmonyMethod(typeof(Patcher).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
            const BindingFlags DF = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            // 服务/产业区：ProduceGoods（反射核过 68 个子类自己声明）
            foreach (var t in typeof(PlayerBuildingAI).Assembly.GetTypes())
            {
                if (!t.IsSubclassOf(typeof(PlayerBuildingAI))) continue;
                var m = t.GetMethod("ProduceGoods", DF);
                if (m == null) continue;
                try { h.Patch(m, HM(nameof(ProducePrefix)), null, null, HM(nameof(ProduceFinalizer))); ok++; }
                catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 {t.Name}.ProduceGoods: {e.Message}"); }
            }
            // 商业/工业/办公：SimulationStepActive 前缀算有效人手，CalculateProductionCapacity 后缀按比例缩产能（反射核过：SimulationStepActive 里调用它）
            foreach (var t in new[] { typeof(CommercialBuildingAI), typeof(IndustrialBuildingAI), typeof(IndustrialExtractorAI), typeof(OfficeBuildingAI) })
            {
                try
                {
                    var step = t.GetMethod("SimulationStepActive", DF); var cap = t.GetMethod("CalculateProductionCapacity", DF);
                    if (step == null || cap == null) throw new Exception("找不到方法");
                    h.Patch(step, HM(nameof(PrivatePrefix)), null, null, HM(nameof(PrivateFinalizer)));
                    h.Patch(cap, null, HM(nameof(CapacityPostfix)));
                    ok += 2;
                }
                catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 {t.Name}: {e.Message}"); }
            }
            patched = true;
            Debug.Log($"[StaffRequired] Patching result: {(fail == 0 ? "Success" : "Partial")}，补丁 {ok} 个，失败 {fail} 个");
        }

        public static void UnpatchAll() { if (patched) { new Harmony(Id).UnpatchAll(Id); patched = false; } }

        [ThreadStatic] static ushort activeService;
        static void ProducePrefix(ushort buildingID, ref Building buildingData, ref int finalProductionRate, int aliveWorkerCount, int workPlaceCount, out bool __state)
        {
            __state = false;
            if (activeService == buildingID) return;   // 子类调 base：只处理一次
            activeService = buildingID; __state = true;
            if (workPlaceCount <= 0) return;           // 没有岗位的设施不管
            var info = buildingData.Info; if (info == null || info.m_buildingAI == null) return;
            int cat = Cats.Of(info.m_buildingAI.GetType());
            float f = Core.Evaluate(buildingID, ref buildingData, info, cat, workPlaceCount, aliveWorkerCount);
            if (f >= 1f || finalProductionRate <= 0) return;
            finalProductionRate = f <= 0f ? 0 : Mathf.Max(1, Mathf.RoundToInt(finalProductionRate * f));
        }
        static Exception ProduceFinalizer(Exception __exception, bool __state)
        {
            if (__state) activeService = 0;
            if (__exception != null) Stats.Error(__exception);
            return __exception;
        }

        [ThreadStatic] static float privFactor;
        [ThreadStatic] static bool privActive;
        static void PrivatePrefix(ushort buildingID, ref Building buildingData)
        {
            privActive = false;
            var info = buildingData.Info; if (info == null) return;
            var ai = info.m_buildingAI as PrivateBuildingAI; if (ai == null) return;
            if ((buildingData.m_flags & (Building.Flags.Abandoned | Building.Flags.Collapsed | Building.Flags.Completed)) != Building.Flags.Completed) return;
            int wp = Core.Workplaces(buildingID, ref buildingData, info);
            if (wp <= 0) return;
            int cat = Cats.Of(ai.GetType());
            privFactor = Core.Evaluate(buildingID, ref buildingData, info, cat, wp, -1);
            privActive = privFactor < 1f;
        }
        static Exception PrivateFinalizer(Exception __exception)
        {
            privActive = false;
            if (__exception != null) Stats.Error(__exception);
            return __exception;
        }
        static void CapacityPostfix(ref int __result)
        {
            if (!privActive || __result <= 0) return;
            __result = Mathf.Max(1, Mathf.RoundToInt(__result * privFactor));   // 停工时降到 1（不给 0，免得原版拿它做除数）
        }
    }

    // ---------------- 计算 ----------------
    public struct Rec
    {
        public string Name; public int Cat, Wp, Hired, Present, Commuting; public float Eff, Att, AttS, Rel; public byte State; public float CommuteSec; public int CommuteN; public uint Frame;
        public int Wp0, Wp1, Wp2, Wp3, Ed0, Ed1, Ed2, Ed3;
    }

    // 一次通勤：按方式分段计帧（每次评估这栋楼时采样一次，精度约 256 帧）
    public class Trip { public uint Start, LastSample; public byte Cur; public uint[] T = new uint[6]; public int Kinds; }
    public class Commute { public float Sec; public uint[] T = new uint[6]; public int Kinds; public float Km; public uint Frame; public ushort Work; }
    public static class Modes
    {
        public const byte Walk = 0, Wait = 1, Transit = 2, Car = 3, Bike = 4, Taxi = 5;
        public static readonly string[] Name = { "步行", "等车", "公共交通", "开车", "自行车", "出租车" };
        public static readonly string[] Kind = { "公交车", "地铁", "火车", "有轨电车", "无轨电车", "渡轮", "单轨", "缆车", "飞艇/直升机/飞机" };
        public static float Minutes(uint frames) { try { return frames * SimulationManager.DAYTIME_FRAME_TO_HOUR * 60f; } catch { return frames / 60f; } }
        public static string Dur(uint frames) { float m = Minutes(frames); int h = (int)(m / 60); return (h > 0 ? h + " 小时 " : "") + ((int)(m % 60)) + " 分"; }
        // 当前在用什么方式；kind 返回公共交通的种类位
        public static byte Detect(uint c, Citizen[] cits, CitizenInstance[] insts, out int kind)
        {
            kind = 0;
            ushort v = cits[c].m_vehicle;
            if (v != 0)
            {
                var vi = Singleton<VehicleManager>.instance.m_vehicles.m_buffer[v].Info;
                var ai = vi != null ? vi.m_vehicleAI : null;
                if (ai is BicycleAI) return Bike;
                if (ai is TaxiAI) return Taxi;
                if (ai is PassengerCarAI) return Car;
                if (ai is BusAI) kind = 1; else if (ai is MetroTrainAI) kind = 2; else if (ai is PassengerTrainAI) kind = 4; else if (ai is TramAI) kind = 8;
                else if (ai is TrolleybusAI) kind = 16; else if (ai is PassengerFerryAI || ai is PassengerShipAI) kind = 32; else if (vi != null && vi.m_vehicleType == VehicleInfo.VehicleType.Monorail) kind = 64;
                else if (ai is CableCarAI) kind = 128; else kind = 256;
                return Transit;
            }
            ushort i = cits[c].m_instance;
            if (i != 0)
            {
                var fl = insts[i].m_flags;
                if ((fl & (CitizenInstance.Flags.WaitingTransport | CitizenInstance.Flags.WaitingTaxi)) != 0) return Wait;
                if ((fl & CitizenInstance.Flags.RidingBicycle) != 0) return Bike;
            }
            return Walk;
        }
        public static string KindNames(int k) { var l = new List<string>(); for (int b = 0; b < Kind.Length; b++) if ((k & (1 << b)) != 0) l.Add(Kind[b]); return string.Join("+", l.ToArray()); }
        public static byte Main(uint[] t) { byte best = Walk; uint bv = 0; for (byte m = 2; m < 6; m++) if (t[m] > bv) { bv = t[m]; best = m; } return best; }
        public static string Describe(Commute c)
        {
            uint tot = 0; foreach (var x in c.T) tot += x; if (tot == 0) tot = 1;
            byte mm = Main(c.T);
            string main = mm == Transit ? "公共交通（" + KindNames(c.Kinds) + "）" : Name[mm];
            var parts = new List<string>();
            for (byte m = 0; m < 6; m++) if (c.T[m] > 0) parts.Add($"{Name[m]} {c.T[m] * 100 / tot}%");
            return main + "｜" + string.Join("，", parts.ToArray());
        }
        public static string Advice(Commute c)
        {
            var s = Settings.I; uint tot = 0; foreach (var x in c.T) tot += x; if (tot == 0) return "";
            bool slow = c.Sec > s.SlowSec; byte mm = Main(c.T);
            if (c.T[Wait] * 100f / tot > s.WaitShare) return $"等车占 {c.T[Wait] * 100 / tot}%：班次不够或线路绕，加车/改线";
            if (!slow) return "通勤还行";
            if (mm == Walk) return c.Km <= s.BikeKm ? $"走路太慢，{c.Km:0.0} 公里内：修自行车道、让他骑车" : $"走路太慢，{c.Km:0.0} 公里：在家和单位附近加公交";
            if (mm == Bike) return $"骑车也慢（{c.Km:0.0} 公里）：太远了，加公交";
            if (mm == Car || mm == Taxi) return "开车也慢：路上堵，考虑公交/地铁分流";
            return "坐公交也慢：线路绕或换乘多，考虑直达线或地铁";
        }
    }

    public static class WorkState
    {
        public static readonly string[] Name = { "工作中", "来上班", "下班中", "在家", "在外面", "其他" };
        // 员工此刻在干什么（相对他的工作单位）
        public static int Of(uint c, Citizen[] cits, CitizenInstance[] insts)
        {
            ushort wb = cits[c].m_workBuilding;
            var loc = cits[c].CurrentLocation;
            if (loc == Citizen.Location.Work && cits[c].GetBuildingByLocation() == wb) return 0;
            if (loc == Citizen.Location.Moving)
            {
                ushort i = cits[c].m_instance;
                if (i != 0)
                {
                    if (insts[i].m_targetBuilding == wb) return 1;
                    if (insts[i].m_sourceBuilding == wb) return 2;
                }
                Trip tr; lock (Core.Trips) Core.Trips.TryGetValue(c, out tr); if (tr != null) return 1;
                return 5;
            }
            if (loc == Citizen.Location.Home) return 3;
            return 4;
        }
        // 「来上班·开车」「下班中·公交车」这种：路上的人带上此刻的交通工具
        public static string Text(uint c, Citizen[] cits, CitizenInstance[] insts)
        {
            int st = Of(c, cits, insts);
            if (st != 1 && st != 2 && st != 5) return Name[st];
            int kind; byte m = Modes.Detect(c, cits, insts, out kind);
            string how = m == Modes.Transit ? Modes.KindNames(kind) : Modes.Name[m];
            return Name[st] + "·" + how;
        }
    }

    // 面板右下角拖拉改大小（UI 单位 = 屏幕像素 × fixedHeight/Screen.height）
    public class Sizer
    {
        bool on; Vector3 start; Vector2 startSize; readonly UIPanel p; readonly Vector2 min;
        public Sizer(UIPanel panel, UIButton handle, Vector2 minSize)
        {
            p = panel; min = minSize;
            handle.eventMouseDown += (c, e) => { on = true; start = Input.mousePosition; startSize = p.size; };
        }
        // 返回 true = 这一帧大小变了；松开鼠标时 done=true
        public bool Update(out bool done)
        {
            done = false; if (!on) return false;
            if (!Input.GetMouseButton(0)) { on = false; done = true; return false; }
            var v = p.GetUIView(); float ratio = v != null ? v.fixedHeight / (float)Screen.height : 1f;
            Vector3 d = Input.mousePosition - start;
            var ns = new Vector2(Mathf.Max(min.x, startSize.x + d.x * ratio), Mathf.Max(min.y, startSize.y - d.y * ratio));
            if (ns == p.size) return false;
            p.size = ns; return true;
        }
        public static UIButton Handle(UIPanel p)
        {
            var b = p.AddUIComponent<UIButton>(); b.width = 18; b.height = 18; b.text = "◢"; b.textScale = 0.8f; b.tooltip = "拖动改变面板大小";
            b.normalBgSprite = "ButtonMenu"; b.hoveredBgSprite = "ButtonMenuHovered"; return b;
        }
    }

    public static class Core
    {
        internal static readonly Dictionary<uint, Trip> Trips = new Dictionary<uint, Trip>();
        internal static readonly Dictionary<uint, Commute> Lasts = new Dictionary<uint, Commute>();
        static readonly Dictionary<Type, FieldInfo[]> wpFields = new Dictionary<Type, FieldInfo[]>();
        public static float CityAtt = -1f;              // 全城平均到岗率（-1 = 还在标定）
        public static float CityCommute = -1f; static int commuteSamples; static uint nextGlobalWarn;   // 全城平均通勤秒数（-1 = 样本不够）
        static void AddCityCommute(float sec) { commuteSamples++; CityCommute = CityCommute < 0 ? sec : CityCommute * 0.98f + sec * 0.02f; if (commuteSamples < 30) { } }
        static long winPresent, winHired; static uint winStart;
        static readonly bool[] ourIcon = new bool[49152];

        // 岗位数：私人建筑按原版公式（PrivateBuildingAI.CalculateWorkplaceCount，种子 = 建筑 ID）
        public static int Workplaces(ushort id, ref Building b, BuildingInfo info)
        {
            int l0, l1, l2, l3; Levels(id, ref b, info, out l0, out l1, out l2, out l3); return l0 + l1 + l2 + l3;
        }
        public static void Levels(ushort id, ref Building b, BuildingInfo info, out int l0, out int l1, out int l2, out int l3)
        {
            l0 = l1 = l2 = l3 = 0;
            var ai = info.m_buildingAI;
            if (ai is PrivateBuildingAI pa) { pa.CalculateWorkplaceCount(info.m_class.m_level, new Randomizer(id), b.Width, b.Length, out l0, out l1, out l2, out l3); return; }
            FieldInfo[] fs;
            var t = ai.GetType();
            lock (wpFields)
            {
                if (!wpFields.TryGetValue(t, out fs))
                {
                    fs = new FieldInfo[4];
                    for (int i = 0; i < 4; i++) fs[i] = t.GetField("m_workPlaceCount" + i, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    wpFields[t] = fs;
                }
            }
            if (fs[0] != null) { l0 = (int)fs[0].GetValue(ai); l1 = (int)fs[1].GetValue(ai); l2 = (int)fs[2].GetValue(ai); l3 = (int)fs[3].GetValue(ai); }
        }

        // 返回产出系数 0..1（1 = 不干预）；顺便更新统计、通勤、图标
        public static float Evaluate(ushort id, ref Building b, BuildingInfo info, int cat, int wp, int aliveHiredFromGame)
        {
            var s = Settings.I;
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            var cm = Singleton<CitizenManager>.instance; var units = cm.m_units.m_buffer; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer;
            int hired = 0, present = 0, commuting = 0, e0 = 0, e1 = 0, e2 = 0, e3 = 0;
            Rec prev; Stats.TryGet(id, out prev);
            float cSum = prev.CommuteSec * prev.CommuteN; int cN = prev.CommuteN;
            uint u = b.m_citizenUnits; int guard = 0;
            while (u != 0 && guard++ < 524288)
            {
                if ((units[u].m_flags & CitizenUnit.Flags.Work) != 0)
                {
                    for (int i = 0; i < 5; i++)
                    {
                        uint c = i == 0 ? units[u].m_citizen0 : i == 1 ? units[u].m_citizen1 : i == 2 ? units[u].m_citizen2 : i == 3 ? units[u].m_citizen3 : units[u].m_citizen4;
                        if (c == 0 || cits[c].Dead || cits[c].m_workBuilding != id) continue;
                        hired++;
                        switch (cits[c].EducationLevel) { case Citizen.Education.Uneducated: e0++; break; case Citizen.Education.OneSchool: e1++; break; case Citizen.Education.TwoSchools: e2++; break; default: e3++; break; }
                        var loc = cits[c].CurrentLocation;
                        Trip tr;
                        lock (Trips) Trips.TryGetValue(c, out tr);
                        if (loc == Citizen.Location.Work)
                        {
                            present++;
                            if (tr != null)
                            {
                                tr.T[tr.Cur] += frame - tr.LastSample;
                                float sec = (frame - tr.Start) / 60f;
                                if (sec > 0 && sec < 3600)
                                {
                                    cSum += sec; cN++; AddCityCommute(sec);
                                    ushort hb = cits[c].m_homeBuilding; var bsx = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
                                    float km = hb != 0 ? (bsx[hb].m_position - b.m_position).magnitude / 1000f : 0f;
                                    lock (Lasts) Lasts[c] = new Commute { Sec = sec, T = tr.T, Kinds = tr.Kinds, Km = km, Frame = frame, Work = id };
                                }
                                lock (Trips) Trips.Remove(c);
                            }
                        }
                        else if (loc == Citizen.Location.Moving)
                        {
                            ushort ii = cits[c].m_instance;
                            bool toWork = (ii != 0 && insts[ii].m_targetBuilding == id) || (cits[c].m_vehicle != 0 && tr != null);
                            if (toWork)
                            {
                                commuting++;
                                int kind; byte mode = Modes.Detect(c, cits, insts, out kind);
                                if (tr == null) { tr = new Trip { Start = frame, LastSample = frame, Cur = mode }; lock (Trips) Trips[c] = tr; }
                                else { tr.T[tr.Cur] += frame - tr.LastSample; tr.LastSample = frame; tr.Cur = mode; }
                                tr.Kinds |= kind;
                            }
                            else if (tr != null) lock (Trips) Trips.Remove(c);
                        }
                        else if (tr != null) lock (Trips) Trips.Remove(c);
                    }
                }
                u = units[u].m_nextUnit;
            }
            if (cN > 50) { cSum = cSum / cN * 50; cN = 50; }   // 滑动平均：最近约 50 次通勤
            // 全城平均到岗率：约 4096 帧（常速一分多钟）一个窗口
            if (hired > 0) { winPresent += present; winHired += hired; }
            if (frame - winStart > 4096) { if (winHired > 50) CityAtt = winPresent / (float)winHired; winPresent = winHired = 0; winStart = frame; }

            int staffBase = aliveHiredFromGame >= 0 ? aliveHiredFromGame : hired;
            float staffing = Mathf.Clamp01(staffBase / (float)wp);
            float att = hired > 0 ? present / (float)hired : 0f;
            // 0.3.0：单次快照波动大（5 个人的小楼到岗率在 0～100% 之间跳），先做指数平滑
            float a = Mathf.Clamp01(s.AttSmooth / 100f);
            float attS = prev.Frame == 0 ? att : prev.AttS * (1f - a) + att * a;
            // 相对到岗：低于「全城平均 × 容差」才算来不了；容差以内的正常波动不扣（回应「用平均总有一半的楼低于平均」）
            // 0.3.1：全城平均到岗率都很低（实测一局只有 5%，444 栋里 271 栋被停）= 全局问题，不按相对到岗扣
            bool global = CityAtt >= 0f && CityAtt * 100f < s.MinCityAtt;
            if (global && frame >= nextGlobalWarn) { nextGlobalWarn = frame + 8192; Debug.Log($"[StaffRequired] 警告：全城平均到岗率只有 {CityAtt * 100:0}%（低于 {s.MinCityAtt:0}%），像是作息、夜间或步速等全局原因，暂不按到岗扣分；在编不足仍照扣"); }
            float rel = CityAtt <= 0f || global ? 1f : Mathf.Min(1f, attS / Mathf.Max(CityAtt * s.AttTolerance / 100f, 0.01f));
            float cAvg = cN > 0 ? cSum / cN : 0f;
            if (s.RequireLongCommute && rel < 1f && (CityCommute <= 0f || commuteSamples < 30 || cN == 0 || cAvg < CityCommute)) rel = 1f;   // 通勤不比全城长：不是交通问题，不扣
            float eff;
            switch (s.Mode)
            {
                case 0: eff = staffing; break;
                case 1: eff = Mathf.Clamp01(present / (float)wp); break;
                default: eff = staffing * rel; break;
            }
            bool on = cat >= 0 && cat < s.CatOn.Length && s.CatOn[cat];
            float stop = s.StopBelowPercent / 100f, full = Mathf.Max(s.FullAtPercent / 100f, stop + 0.01f);
            float factor = 1f; byte state = 0;
            if (on)
            {
                if (eff < stop) { factor = 0f; state = 2; }
                else if (eff < full) { factor = eff / full; state = 1; }
            }
            // 图标：只撤掉自己加的，不动原版的
            var noWorkers = new Notification.ProblemStruct(Notification.Problem1.NoWorkers);
            if (id < ourIcon.Length)
            {
                if (state == 2 && s.ShowIcon) { b.m_problems = Notification.AddProblems(b.m_problems, noWorkers); ourIcon[id] = true; }
                else if (ourIcon[id]) { b.m_problems = Notification.RemoveProblems(b.m_problems, noWorkers); ourIcon[id] = false; }
            }
            int l0, l1, l2, l3; Levels(id, ref b, info, out l0, out l1, out l2, out l3);
            Stats.Put(id, new Rec { Name = prev.Name ?? Singleton<BuildingManager>.instance.GetBuildingName(id, InstanceID.Empty) ?? info.name, Cat = cat, Wp = wp, Hired = hired, Present = present, Commuting = commuting,
                Eff = eff, Att = att, AttS = attS, Rel = rel, State = on ? state : (byte)3, CommuteSec = cN > 0 ? cSum / cN : 0f, CommuteN = cN, Frame = frame,
                Wp0 = l0, Wp1 = l1, Wp2 = l2, Wp3 = l3, Ed0 = e0, Ed1 = e1, Ed2 = e2, Ed3 = e3 });
            return factor;
        }

        public static void ResetCommute() { CityCommute = -1f; commuteSamples = 0; }
        public static void ClearIcons() { Array.Clear(ourIcon, 0, ourIcon.Length); lock (Trips) Trips.Clear(); lock (Lasts) Lasts.Clear(); }

        // 某栋楼的员工（市民 ID）
        public static List<uint> Workers(ushort id)
        {
            var l = new List<uint>();
            var cm = Singleton<CitizenManager>.instance; var units = cm.m_units.m_buffer; var cits = cm.m_citizens.m_buffer;
            uint u = Singleton<BuildingManager>.instance.m_buildings.m_buffer[id].m_citizenUnits; int guard = 0;
            while (u != 0 && guard++ < 524288)
            {
                if ((units[u].m_flags & CitizenUnit.Flags.Work) != 0)
                    foreach (var c in new[] { units[u].m_citizen0, units[u].m_citizen1, units[u].m_citizen2, units[u].m_citizen3, units[u].m_citizen4 })
                        if (c != 0 && !cits[c].Dead && cits[c].m_workBuilding == id) l.Add(c);
                u = units[u].m_nextUnit;
            }
            return l;
        }
    }

    // ---------------- 没车的线路：候车的人放弃 ----------------
    public class Threading : ThreadingExtensionBase
    {
        public override void OnUpdate(float realTimeDelta, float simulationTimeDelta)
        {
            bool mod = (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
            if (mod && Input.GetKeyDown(KeyCode.C)) TablePanel.Toggle();
        }
        public override void OnAfterSimulationFrame()
        {
            try { Transit.Tick(); } catch (Exception e) { Stats.Error(e); }
        }
    }

    public static class Transit
    {
        static readonly Dictionary<ushort, uint> emptySince = new Dictionary<ushort, uint>();
        static readonly List<Vector3> deadStops = new List<Vector3>();
        static readonly List<string> deadNames = new List<string>();
        public static int GaveUp; static int lastLogged; static uint nextLog;
        public static void Reset() { emptySince.Clear(); GaveUp = 0; lastLogged = 0; }

        public static void Tick()
        {
            var sm = Singleton<SimulationManager>.instance; uint frame = sm.m_currentFrameIndex;
            if ((frame & 255) != 0 || !Settings.I.GiveUpNoBus) return;
            var tm = Singleton<TransportManager>.instance; var lines = tm.m_lines.m_buffer; var nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            deadStops.Clear(); deadNames.Clear();
            for (ushort l = 1; l < tm.m_lines.m_size; l++)
            {
                if ((lines[l].m_flags & TransportLine.Flags.Created) == 0 || lines[l].m_stops == 0) { emptySince.Remove(l); continue; }
                if (lines[l].CountVehicles(l) > 0) { emptySince.Remove(l); continue; }
                uint since; if (!emptySince.TryGetValue(l, out since)) { emptySince[l] = frame; continue; }
                if (frame - since < (uint)Settings.I.NoBusFrames) continue;
                ushort st = lines[l].m_stops; int guard = 0;
                do { deadStops.Add(nodes[st].m_position); st = TransportLine.GetNextStop(st); } while (st != 0 && st != lines[l].m_stops && guard++ < 1024);
                if (deadNames.Count < 8) { string nm = ""; try { nm = tm.GetLineName(l); } catch { } deadNames.Add(string.IsNullOrEmpty(nm) ? "线路 " + lines[l].m_lineNumber : nm); }
            }
            if (deadStops.Count == 0) return;
            var insts = Singleton<CitizenManager>.instance.m_instances.m_buffer; int n = 0;
            for (int i = 1; i < insts.Length; i++)
            {
                if ((insts[i].m_flags & (CitizenInstance.Flags.Created | CitizenInstance.Flags.WaitingTransport)) != (CitizenInstance.Flags.Created | CitizenInstance.Flags.WaitingTransport)) continue;
                Vector3 p = insts[i].GetLastFramePosition();
                foreach (var d in deadStops)
                    if ((d - p).sqrMagnitude < 400f)   // 站点 20 米内
                    {
                        // 让原版按「等烦了」处理：它会放弃这趟公交，改走路或换方式（原版 HumanAI 逐帧里会读写 m_waitCounter，已核）
                        insts[i].m_waitCounter = 255;
                        insts[i].m_flags |= CitizenInstance.Flags.BoredOfWaiting;
                        n++; break;
                    }
            }
            GaveUp += n;
            if (n > 0 && frame >= nextLog) { nextLog = frame + 4096; Debug.Log($"[StaffRequired] 公交：{deadNames.Count} 条线路一辆车都没有（{string.Join("、", deadNames.ToArray())}），这次让站点附近 {n} 个候车的人放弃等车（累计 {GaveUp}）"); }
        }
    }

    // ---------------- 统计与日志 ----------------
    static class Stats
    {
        static readonly Dictionary<ushort, Rec> recs = new Dictionary<ushort, Rec>();
        static DateTime nextLog = DateTime.MinValue;
        static int errors;
        static readonly string[] StateName = { "正常", "降效", "停工", "未启用" };

        public static void Reset() { lock (recs) recs.Clear(); Core.CityAtt = -1f; Core.ResetCommute(); Core.ClearIcons(); }
        public static bool TryGet(ushort id, out Rec r) { lock (recs) return recs.TryGetValue(id, out r); }
        public static void Put(ushort id, Rec r)
        {
            lock (recs) recs[id] = r;
            if (DateTime.Now >= nextLog) { nextLog = DateTime.Now.AddMinutes(2); Debug.Log(Summary(false)); }
        }
        public static void Error(Exception e) { if (errors++ < 5) Debug.LogWarning("[StaffRequired] 内部异常（来自游戏或其他 mod，已原样抛出）: " + e.GetType().Name + " " + e.Message); }

        public static string Line(ushort id, Rec r) =>
            $"{r.Name}（{Cats.Names[r.Cat].Split('（')[0]}）有效人手 {r.Eff * 100:0}% {StateName[r.State]}｜在编 {r.Hired}/{r.Wp} 到岗 {r.Present} 在路上 {r.Commuting}｜通勤 {(r.CommuteN > 0 ? r.CommuteSec.ToString("0") + " 秒" : "未测到")}";

        public static string CommuteDump()
        {
            ushort id = 0; try { id = WorldInfoPanel.GetCurrentInstanceID().Building; } catch { }
            if (id == 0) return "[StaffRequired] 员工通勤：没有选中建筑";
            var sb = new StringBuilder($"[StaffRequired] 员工通勤：{Singleton<BuildingManager>.instance.GetBuildingName(id, InstanceID.Empty)}");
            foreach (var c in Core.Workers(id))
            {
                Commute cm; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(c, out cm);
                sb.Append("\n   ").Append(Singleton<CitizenManager>.instance.GetCitizenName(c)).Append("：").Append(has ? $"{cm.Sec:0} 秒 {cm.Km:0.0}km {Modes.Describe(cm)} → {Modes.Advice(cm)}" : "还没测到");
            }
            return sb.ToString();
        }

        public static string Summary(bool all)
        {
            int[] n = new int[4]; var list = new List<KeyValuePair<ushort, Rec>>();
            lock (recs) foreach (var kv in recs) { n[kv.Value.State]++; list.Add(kv); }
            var s = Settings.I;
            string clock = ""; try { var sm = Singleton<SimulationManager>.instance; float h = sm.m_currentDayTimeHour; clock = $"昼夜时钟 {(int)h:00}:{(int)((h % 1f) * 60):00}（{(sm.m_isNightTime ? "夜里" : "白天")}），"; } catch { }
            var sb = new StringBuilder($"[StaffRequired] 统计：{clock}涉及 {list.Count} 栋，正常 {n[0]}，降效 {n[1]}，停工 {n[2]}，未启用类型 {n[3]}（口径={(s.Mode == 0 ? "在编" : s.Mode == 1 ? "到岗绝对" : "到岗对比全城")}，全城平均到岗率 {(Core.CityAtt < 0 ? "标定中" : (Core.CityAtt * 100).ToString("0") + "%")}，停工线 {s.StopBelowPercent}% / 满效线 {s.FullAtPercent}%）");
            list.Sort((a, b) => a.Value.Eff.CompareTo(b.Value.Eff));
            int shown = 0;
            foreach (var kv in list) { if (!all && (kv.Value.State == 0 || kv.Value.State == 3)) continue; if (shown++ >= (all ? 200 : 15)) break; sb.Append("\n   ").Append(Line(kv.Key, kv.Value)); }
            return sb.ToString();
        }
    }

    // ---------------- 员工面板 ----------------
    public class InspectorPanel : UIPanel
    {
        static InspectorPanel inst;
        UILabel title, body, legend, mini; UIButton collapseBtn; UIDragHandle drag;
        readonly List<UIComponent> fixedParts = new List<UIComponent>();
        float next, nextLog; ushort lastId; Sizer resize; UIButton sizer;
        bool showList; UIButton listBtn; readonly List<UIButton> rows = new List<UIButton>(); readonly List<uint> rowCit = new List<uint>();
        const float FullHeight = 330f, CollapsedHeight = 40f;

        public static void Create() { if (inst == null) inst = (InspectorPanel)UIView.GetAView().AddUIComponent(typeof(InspectorPanel)); }
        public static void Destroy() { if (inst != null) { UnityEngine.Object.Destroy(inst.gameObject); inst = null; } }
        public static void ResetPos() { if (inst != null) { inst.relativePosition = new Vector3(Settings.I.PanelX, Settings.I.PanelY); inst.ApplyCollapse(); } }

        public override void Start()
        {
            base.Start();
            backgroundSprite = "MenuPanel2"; width = 380; height = FullHeight; isVisible = false;
            relativePosition = new Vector3(Settings.I.PanelX, Settings.I.PanelY);
            // 整块面板可拖动：拖手柄铺满底层，文字不接收鼠标
            drag = AddUIComponent<UIDragHandle>(); drag.width = width; drag.height = FullHeight; drag.relativePosition = Vector3.zero; drag.target = this;
            drag.eventMouseUp += (c, p) => { ClampOnScreen(); Settings.I.PanelX = relativePosition.x; Settings.I.PanelY = relativePosition.y; Settings.Save(); };
            title = AddUIComponent<UILabel>(); title.isInteractive = false; title.textScale = 1f; title.relativePosition = new Vector3(12, 10);
            collapseBtn = AddUIComponent<UIButton>();
            collapseBtn.width = 28; collapseBtn.height = 26; collapseBtn.relativePosition = new Vector3(width - 36, 6);
            collapseBtn.normalBgSprite = "ButtonMenu"; collapseBtn.hoveredBgSprite = "ButtonMenuHovered"; collapseBtn.tooltip = "折叠 / 展开";
            collapseBtn.eventClick += (c, p) => { Settings.I.PanelCollapsed = !Settings.I.PanelCollapsed; Settings.Save(); ApplyCollapse(); };
            mini = AddUIComponent<UILabel>(); mini.isInteractive = false; mini.textScale = 0.75f; mini.relativePosition = new Vector3(12, 26);
            body = AddUIComponent<UILabel>(); body.isInteractive = false; body.textScale = 0.75f; body.relativePosition = new Vector3(12, 40);
            body.autoSize = false; body.wordWrap = true; body.width = 356; body.height = 230;
            legend = AddUIComponent<UILabel>(); legend.isInteractive = false; legend.textScale = 0.65f; legend.relativePosition = new Vector3(12, 272);
            legend.autoSize = false; legend.wordWrap = true; legend.width = 356; legend.height = 54;
            legend.text = "有效人手 = 在编率 × 到岗系数；平滑到岗率低于「全城平均×容差」且通勤比全城长才扣。Ctrl+Shift+C 打开居民通勤表。「员工通勤」按钮看每个人怎么来上班、花多久和建议（点名字跳过去）。图例：有效人手 = 在编率 ×（本楼到岗率 ÷ 全城平均到岗率），低于停工线就停工。按住面板空白处可拖动。学历按员工本人统计（高学历可能顶低学历岗位）。";
            listBtn = AddUIComponent<UIButton>(); listBtn.width = 92; listBtn.height = 22; listBtn.relativePosition = new Vector3(width - 134, 8); listBtn.textScale = 0.7f;
            listBtn.normalBgSprite = "ButtonMenu"; listBtn.hoveredBgSprite = "ButtonMenuHovered"; listBtn.text = "员工通勤";
            listBtn.eventClick += (c, p) => { showList = !showList; next = 0; };
            for (int i = 0; i < 40; i++)
            {
                var b = AddUIComponent<UIButton>(); b.width = 356; b.height = 18; b.relativePosition = new Vector3(12, 40 + i * 19);
                b.textScale = 0.62f; b.textHorizontalAlignment = UIHorizontalAlignment.Left; b.textPadding = new RectOffset(4, 2, 3, 0);
                b.normalBgSprite = "ButtonMenu"; b.hoveredBgSprite = "ButtonMenuHovered"; b.isVisible = false;
                int idx = i; b.eventClick += (c, p) => JumpTo(idx);
                rows.Add(b); rowCit.Add(0);
            }
            fixedParts.Add(drag); fixedParts.Add(title); fixedParts.Add(collapseBtn); fixedParts.Add(mini);
            sizer = Sizer.Handle(this); resize = new Sizer(this, sizer, new Vector2(320, 240));
            size = new Vector2(Mathf.Max(320, Settings.I.PanelW), Mathf.Max(240, Settings.I.PanelH));
            Layout();
            ApplyCollapse();
        }

        void ClampOnScreen()
        {
            var v = GetUIView(); if (v == null) return;
            var res = v.GetScreenResolution();
            relativePosition = new Vector3(Mathf.Clamp(relativePosition.x, 0, Mathf.Max(0, res.x - 60)), Mathf.Clamp(relativePosition.y, 0, Mathf.Max(0, res.y - 40)));
        }

        void Layout()
        {
            drag.width = width; drag.height = height;
            collapseBtn.relativePosition = new Vector3(width - 36, 6); listBtn.relativePosition = new Vector3(width - 134, 8);
            body.width = width - 24; body.height = Mathf.Max(60, height - 110);
            legend.width = width - 24; legend.relativePosition = new Vector3(12, height - 60);
            int nRows = Mathf.Clamp((int)((height - 110) / 19), 3, rows.Count);
            for (int i = 0; i < rows.Count; i++) { rows[i].width = width - 24; if (i >= nRows) rows[i].isVisible = false; }
            visibleRows = nRows;
            sizer.relativePosition = new Vector3(width - 20, height - 20);
        }
        int visibleRows = 12;

        void ApplyCollapse()
        {
            bool col = Settings.I.PanelCollapsed;
            body.isVisible = !col && !showList; legend.isVisible = !col; mini.isVisible = col; if (listBtn != null) listBtn.isVisible = !col;
            foreach (var b in rows) if (col || !showList) b.isVisible = false;
            height = col ? CollapsedHeight : Mathf.Max(240, Settings.I.PanelH); drag.height = height;
            if (sizer != null) { sizer.isVisible = !col; Layout(); }
            collapseBtn.text = col ? "＋" : "－";
            ClampOnScreen();
        }

        void JumpTo(int idx)
        {
            if (idx >= rowCit.Count || rowCit[idx] == 0) return;
            var cam = ToolsModifierControl.cameraController; if (cam == null) return;
            uint c = rowCit[idx]; var cits = Singleton<CitizenManager>.instance.m_citizens.m_buffer;
            ushort i = cits[c].m_instance;
            if (i != 0) { var id = InstanceID.Empty; id.Citizen = c; cam.SetTarget(id, Singleton<CitizenManager>.instance.m_instances.m_buffer[i].GetLastFramePosition(), true); }
            else { ushort hb = cits[c].GetBuildingByLocation(); if (hb == 0) hb = cits[c].m_homeBuilding; if (hb != 0) { var id = InstanceID.Empty; id.Building = hb; cam.SetTarget(id, Singleton<BuildingManager>.instance.m_buildings.m_buffer[hb].m_position, true); } }
        }

        void FillList(ushort bid)
        {
            var ws = Core.Workers(bid);
            var items = new List<KeyValuePair<uint, string>>();
            var order = new List<KeyValuePair<float, uint>>();
            foreach (var c in ws)
            {
                Commute cm; Trip tr; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(c, out cm); lock (Core.Trips) Core.Trips.TryGetValue(c, out tr);
                float key = has ? cm.Sec : tr != null ? (Singleton<SimulationManager>.instance.m_currentFrameIndex - tr.Start) / 60f : -1f;
                order.Add(new KeyValuePair<float, uint>(key, c));
            }
            order.Sort((a, b) => b.Key.CompareTo(a.Key));
            var cmg = Singleton<CitizenManager>.instance;
            for (int i = 0; i < rows.Count; i++)
            {
                bool show = i < order.Count && i < visibleRows; rows[i].isVisible = show; rowCit[i] = show ? order[i].Value : 0;
                if (!show) continue;
                uint c = order[i].Value; string nm = cmg.GetCitizenName(c) ?? "市民";
                Commute cm; Trip tr; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(c, out cm); lock (Core.Trips) Core.Trips.TryGetValue(c, out tr);
                string line;
                var cz = Singleton<CitizenManager>.instance; string wst = WorkState.Text(c, cz.m_citizens.m_buffer, cz.m_instances.m_buffer);
                nm = $"[{wst}] " + nm;
                if (tr != null) line = $"{nm}　正在路上 {(Singleton<SimulationManager>.instance.m_currentFrameIndex - tr.Start) / 60f:0} 秒（{Modes.Name[tr.Cur]}）";
                else if (has) line = $"{nm}　{cm.Sec:0} 秒（游戏内 {Modes.Dur((uint)(cm.Sec * 60))}）{cm.Km:0.0}km　{Modes.Describe(cm)}　→ {Modes.Advice(cm)}";
                else line = $"{nm}　还没测到通勤";
                rows[i].text = line;
                rows[i].textColor = has && cm.Sec > Settings.I.SlowSec ? new Color(1f, 0.6f, 0.4f) : Color.white;
                rows[i].tooltip = line;
            }
            if (order.Count > visibleRows && visibleRows > 0) rows[visibleRows - 1].text += $"　……共 {order.Count} 人，全部写进日志用设置页按钮";
        }

        public override void Update()
        {
            base.Update();
            bool done;
            if (resize != null && resize.Update(out done)) { Layout(); next = 0; }
            if (resize != null) { resize.Update(out done); if (done) { Settings.I.PanelW = width; Settings.I.PanelH = height; Settings.Save(); } }
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 0.5f;
            var s = Settings.I;
            ushort id = 0;
            try { id = WorldInfoPanel.GetCurrentInstanceID().Building; } catch { }
            Rec r; bool has = id != 0 && Stats.TryGet(id, out r) && r.Wp > 0;
            if (!has || !s.ShowPanel || (Cats.IsPrivate(Stats.TryGet(id, out r) ? r.Cat : 0) && !s.PanelPrivate)) { if (isVisible) isVisible = false; return; }
            Stats.TryGet(id, out r);
            if (!isVisible) isVisible = true;
            string[] st = { "正常", "降效", "停工", "这类建筑未启用" };
            title.text = r.Name;
            mini.text = $"有效人手 {r.Eff * 100:0}% · {st[r.State]}";
            var d = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int u0 = (int)d.m_educated0Data.m_finalUnemployed, u1 = (int)d.m_educated1Data.m_finalUnemployed, u2 = (int)d.m_educated2Data.m_finalUnemployed, u3 = (int)d.m_educated3Data.m_finalUnemployed;
            var sb = new StringBuilder();
            sb.Append($"类型：{Cats.Names[r.Cat]}\n");
            sb.Append($"岗位 {r.Wp}：无学历 {r.Wp0}　小学 {r.Wp1}　中学 {r.Wp2}　大学 {r.Wp3}\n");
            sb.Append($"在编 {r.Hired}：无学历 {r.Ed0}　小学 {r.Ed1}　中学 {r.Ed2}　大学 {r.Ed3}\n");
            { var wsc = Core.Workers(id); var cc = Singleton<CitizenManager>.instance; int[] k = new int[WorkState.Name.Length]; foreach (var w in wsc) k[WorkState.Of(w, cc.m_citizens.m_buffer, cc.m_instances.m_buffer)]++;
              sb.Append($"员工此刻：工作中 {k[0]}　来上班 {k[1]}　下班中 {k[2]}　在家 {k[3]}　在外面 {k[4]}\n"); }
            sb.Append($"到岗 {r.Present}　本楼到岗率 {r.Att * 100:0}%（平滑 {r.AttS * 100:0}%）\n");
            if (Core.CityAtt >= 0 && Core.CityAtt * 100 < s.MinCityAtt) sb.Append($"⚠ 全城平均到岗率只有 {Core.CityAtt * 100:0}%：全局问题（作息/步速），暂不按到岗扣\n");
            sb.Append($"全城平均到岗率 {(Core.CityAtt < 0 ? "标定中" : (Core.CityAtt * 100).ToString("0") + "%")}，容差线 {(Core.CityAtt < 0 ? "-" : (Core.CityAtt * s.AttTolerance).ToString("0") + "%")}；全城平均通勤 {(Core.CityCommute < 0 ? "标定中" : Core.CityCommute.ToString("0") + " 秒")}\n");
            sb.Append($"平均通勤：{(r.CommuteN > 0 ? r.CommuteSec.ToString("0") + " 秒（游戏内，最近 " + r.CommuteN + " 次）" : "还没测到")}\n");
            sb.Append($"有效人手 {r.Eff * 100:0}% → {st[r.State]}（停工线 {s.StopBelowPercent}%，满效线 {s.FullAtPercent}%）\n");
            sb.Append($"全城失业：无学历 {u0}　小学 {u1}　中学 {u2}　大学 {u3}\n");
            // 诊断
            var why = new List<string>();
            if (r.Hired < r.Wp * 0.5f)
            {
                if (r.Wp3 > r.Ed3 && u3 == 0) why.Add("招不到大学学历（全城没有失业的大学生）");
                if (r.Wp2 > r.Ed2 && u2 + u3 == 0) why.Add("招不到中学学历");
                if (u0 + u1 + u2 + u3 == 0) why.Add("全城没有失业者，招不到人");
                if (why.Count == 0) why.Add("缺人：在编不到一半（可能是刚建好、或附近没人住）");
            }
            if (r.Rel < 1f) why.Add($"员工来不了：平滑到岗率是全城平均的 {r.AttS / Mathf.Max(Core.CityAtt, 0.01f) * 100:0}%（容差 {s.AttTolerance:0}%），通勤 {r.CommuteSec:0} 秒 > 全城 {Core.CityCommute:0} 秒，检查道路、公交");
            else if (Core.CityAtt > 0 && r.Hired > 0 && r.AttS < Core.CityAtt * s.AttTolerance / 100f) why.Add("到岗偏低，但通勤不比全城长（不算交通问题，不扣）");
            sb.Append("诊断：").Append(why.Count > 0 ? string.Join("；", why.ToArray()) : "没有发现问题");
            // 通勤方式占比（最近测到的员工）
            var wsx = Core.Workers(id); uint[] mt = new uint[6]; int mn = 0; var slowList = new List<string>();
            foreach (var c in wsx) { Commute cm; bool got; lock (Core.Lasts) got = Core.Lasts.TryGetValue(c, out cm); if (!got) continue; mn++; mt[Modes.Main(cm.T)]++; if (cm.Sec > s.SlowSec && slowList.Count < 5) slowList.Add($"{Singleton<CitizenManager>.instance.GetCitizenName(c)} {cm.Sec:0}秒 {Modes.Name[Modes.Main(cm.T)]} {cm.Km:0.0}km：{Modes.Advice(cm)}"); }
            if (mn > 0) { sb.Append($"\n通勤方式（{mn} 人）："); for (int m = 0; m < 6; m++) if (m != 1 && mt[m] > 0) sb.Append($"{Modes.Name[m]} {mt[m] * 100 / mn}%　"); }
            body.text = sb.ToString();
            body.isVisible = !showList && !s.PanelCollapsed;
            listBtn.text = showList ? "返回概况" : "员工通勤";
            if (showList && !s.PanelCollapsed) FillList(id); else foreach (var b in rows) b.isVisible = false;
            if (s.LogSelected && (id != lastId || Time.realtimeSinceStartup >= nextLog))
            {
                lastId = id; nextLog = Time.realtimeSinceStartup + 5f;
                var smx = Singleton<SimulationManager>.instance;
                Debug.Log($"[StaffRequired] 岗位诊断（{(int)smx.m_currentDayTimeHour:00}:{(int)((smx.m_currentDayTimeHour % 1f) * 60):00} {(smx.m_isNightTime ? "夜" : "昼")}）：{Stats.Line(id, r)}｜岗位 {r.Wp0}/{r.Wp1}/{r.Wp2}/{r.Wp3} 在编学历 {r.Ed0}/{r.Ed1}/{r.Ed2}/{r.Ed3} 全城失业 {u0}/{u1}/{u2}/{u3}｜{string.Join("；", why.ToArray())}" + (slowList.Count > 0 ? "｜慢通勤：" + string.Join("；", slowList.ToArray()) : ""));
            }
        }
    }

    // ---------------- 居民通勤表 ----------------
    public class ResRow
    {
        public uint Cit; public string Name, Age, Edu, Home, HomeD, Work, WorkD, Mode, Advice, Where, St; public float Km, Sec; public uint[] T;
        public string Key(int col) { switch (col) { case 0: return Name; case 1: return Home; case 2: return Work; case 5: return Mode; case 6: return Where; default: return ""; } }
    }

    public class TablePanel : UIPanel
    {
        static TablePanel inst;
        const float W = 900f, FullH = 560f, ColH = 40f;
        static readonly string[] Cols = { "姓名", "住所（区）", "上班地点（区）", "距离", "通勤", "平时方式", "此刻（交通工具）" };
        static readonly float[] ColX = { 8, 108, 300, 492, 552, 628, 760 };
        static readonly string[] ModeFilter = { "全部", "步行", "公共交通", "开车", "自行车", "出租车", "还没测到" };
        readonly List<ResRow> all = new List<ResRow>(); List<ResRow> view = new List<ResRow>();
        readonly List<UIButton> rowBtn = new List<UIButton>(); readonly List<UILabel[]> rowCells = new List<UILabel[]>();
        readonly List<UIButton> headBtn = new List<UIButton>();
        UILabel status, title; UITextField filter; UIButton modeBtn, slowBtn, stateBtn, collapseBtn, closeBtn, sizer; UIDragHandle drag;
        int sortCol = 4; bool desc = true, onlySlow; int modeIdx, stateIdx, page; float nextRefresh;
        const int MaxRows = 40; int Rows = 20; Sizer resize; readonly float[] baseX = { 8, 108, 300, 492, 552, 628, 760 };

        public static void Create() { if (inst == null) { inst = (TablePanel)UIView.GetAView().AddUIComponent(typeof(TablePanel)); } }
        public static void Destroy() { if (inst != null) { UnityEngine.Object.Destroy(inst.gameObject); inst = null; } }
        public static void Toggle() { if (inst == null) return; inst.isVisible = !inst.isVisible; if (inst.isVisible) inst.Refresh(); }

        public override void Start()
        {
            base.Start();
            backgroundSprite = "MenuPanel2"; width = W; height = FullH; isVisible = false;
            relativePosition = new Vector3(Settings.I.TableX, Settings.I.TableY);
            drag = AddUIComponent<UIDragHandle>(); drag.width = W; drag.height = FullH; drag.relativePosition = Vector3.zero; drag.target = this;
            drag.eventMouseUp += (c, p) => { Settings.I.TableX = relativePosition.x; Settings.I.TableY = relativePosition.y; Settings.Save(); };
            title = AddUIComponent<UILabel>(); title.isInteractive = false; title.text = "居民通勤表（Ctrl+Shift+C 开关，按住空白处拖动）"; title.relativePosition = new Vector3(10, 10);
            collapseBtn = Btn("－", W - 36, 6, 28, () => { Settings.I.TableCollapsed = !Settings.I.TableCollapsed; Settings.Save(); ApplyCollapse(); });
            closeBtn = Btn("×", W - 68, 6, 28, () => isVisible = false);
            // 工具栏
            filter = AddUIComponent<UITextField>(); filter.relativePosition = new Vector3(10, 40); filter.width = 220; filter.height = 24;
            filter.normalBgSprite = "TextFieldPanel"; filter.hoveredBgSprite = "TextFieldPanelHovered"; filter.focusedBgSprite = "TextFieldPanel"; filter.selectionSprite = "EmptySprite";
            filter.builtinKeyNavigation = true; filter.isInteractive = true; filter.readOnly = false; filter.padding = new RectOffset(6, 6, 4, 0); filter.textScale = 0.8f;
            filter.tooltip = "按姓名、住所、上班地点、区名筛选（包含即可）";
            filter.eventTextChanged += (c, t) => { page = 0; Apply(); };
            modeBtn = Btn("方式：全部", 240, 40, 120, () => { modeIdx = (modeIdx + 1) % ModeFilter.Length; page = 0; Apply(); });
            slowBtn = Btn("只看慢的：关", 366, 40, 110, () => { onlySlow = !onlySlow; page = 0; Apply(); });
            stateBtn = Btn("此刻：全部", 10, 6 + 0, 1, () => { stateIdx = (stateIdx + 1) % (WorkState.Name.Length + 1); page = 0; Apply(); });
            Btn("上一页", 482, 40, 70, () => { if (page > 0) page--; Apply(); });
            Btn("下一页", 556, 40, 70, () => { if ((page + 1) * Rows < view.Count) page++; Apply(); });
            Btn("刷新", 630, 40, 60, Refresh);
            Btn("导出 CSV", 694, 40, 90, Export);
            stateBtn.relativePosition = new Vector3(788, 40); stateBtn.width = 104;
            status = AddUIComponent<UILabel>(); status.isInteractive = false; status.textScale = 0.7f; status.relativePosition = new Vector3(10, 70);
            // 表头（点了排序）
            for (int c = 0; c < Cols.Length; c++)
            {
                int k = c; float w = (c + 1 < ColX.Length ? ColX[c + 1] : W - 8) - ColX[c] - 4;
                var hb = Btn(Cols[c], ColX[c], 90, w, () => { if (sortCol == k) desc = !desc; else { sortCol = k; desc = k == 3 || k == 4; } Apply(); });
                hb.textScale = 0.72f; headBtn.Add(hb);
            }
            for (int i = 0; i < MaxRows; i++)
            {
                var rb = AddUIComponent<UIButton>(); rb.width = W - 16; rb.height = 21; rb.relativePosition = new Vector3(8, 116 + i * 22);
                rb.normalBgSprite = i % 2 == 0 ? "ButtonMenu" : ""; rb.hoveredBgSprite = "ButtonMenuHovered"; rb.opacity = 0.9f;
                int idx = i; rb.eventClick += (c, p) => Jump(idx);
                rowBtn.Add(rb);
                var cells = new UILabel[Cols.Length];
                for (int c = 0; c < Cols.Length; c++)
                {
                    var l = AddUIComponent<UILabel>(); l.isInteractive = false; l.textScale = 0.65f; l.relativePosition = new Vector3(ColX[c] + 4, 120 + i * 22);
                    l.autoSize = false; l.width = (c + 1 < ColX.Length ? ColX[c + 1] : W - 8) - ColX[c] - 8; l.height = 18; l.wordWrap = false;
                    cells[c] = l;
                }
                rowCells.Add(cells);
            }
            sizer = Sizer.Handle(this); resize = new Sizer(this, sizer, new Vector2(700, 300));
            size = new Vector2(Mathf.Max(700, Settings.I.TableW), Mathf.Max(300, Settings.I.TableH));
            Layout();
            ApplyCollapse();
        }

        // 按当前大小重排：列宽按比例拉伸，行数按高度
        void Layout()
        {
            float sx = width / W;
            for (int c = 0; c < ColX.Length; c++) ColX[c] = baseX[c] * sx;
            for (int c = 0; c < headBtn.Count; c++) { headBtn[c].relativePosition = new Vector3(ColX[c], 90); headBtn[c].width = (c + 1 < ColX.Length ? ColX[c + 1] : width - 8) - ColX[c] - 4; }
            for (int i = 0; i < rowBtn.Count; i++)
            {
                rowBtn[i].width = width - 16;
                for (int c = 0; c < rowCells[i].Length; c++) { var l = rowCells[i][c]; l.relativePosition = new Vector3(ColX[c] + 4, 120 + i * 22); l.width = (c + 1 < ColX.Length ? ColX[c + 1] : width - 8) - ColX[c] - 8; }
            }
            Rows = Mathf.Clamp((int)((height - 128) / 22), 3, MaxRows);
            drag.width = width; drag.height = height;
            collapseBtn.relativePosition = new Vector3(width - 36, 6); closeBtn.relativePosition = new Vector3(width - 68, 6);
            sizer.relativePosition = new Vector3(width - 20, height - 20);
        }

        UIButton Btn(string t, float x, float y, float w, Action a)
        {
            var b = AddUIComponent<UIButton>(); b.text = t; b.textScale = 0.75f; b.width = w; b.height = 24; b.relativePosition = new Vector3(x, y);
            b.normalBgSprite = "ButtonMenu"; b.hoveredBgSprite = "ButtonMenuHovered"; b.pressedBgSprite = "ButtonMenuPressed";
            b.eventClick += (c, p) => a(); return b;
        }

        void ApplyCollapse()
        {
            bool col = Settings.I.TableCollapsed;
            foreach (UIComponent c in components) if (c != drag && c != title && c != collapseBtn && c != closeBtn && c != sizer) c.isVisible = !col;
            height = col ? ColH : Mathf.Max(300, Settings.I.TableH); drag.height = height; collapseBtn.text = col ? "＋" : "－";
            if (sizer != null) { sizer.isVisible = !col; sizer.relativePosition = new Vector3(width - 20, height - 20); }
            if (!col) Apply();
        }

        static string Dn(byte d) { if (d == 0) return ""; try { return Singleton<DistrictManager>.instance.GetDistrictName(d); } catch { return ""; } }

        // 统计全城有工作的居民（主线程，点刷新/打开时跑一次）
        void Refresh()
        {
            all.Clear();
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var bm = Singleton<BuildingManager>.instance; var bs = bm.m_buildings.m_buffer; var dm = Singleton<DistrictManager>.instance;
            var bname = new Dictionary<ushort, string>(); var bdist = new Dictionary<ushort, string>();
            Func<ushort, string> BN = b => { string n; if (!bname.TryGetValue(b, out n)) { n = bm.GetBuildingName(b, InstanceID.Empty) ?? ""; bname[b] = n; } return n; };
            Func<ushort, string> BD = b => { string n; if (!bdist.TryGetValue(b, out n)) { n = Dn(dm.GetDistrict(bs[b].m_position)); bdist[b] = n; } return n; };
            string[] age = { "儿童", "青少年", "青年", "成年", "老年" }; string[] edu = { "无学历", "小学", "中学", "大学" };
            var insts = cm.m_instances.m_buffer;
            for (uint c = 1; c < cits.Length; c++)
            {
                if ((cits[c].m_flags & Citizen.Flags.Created) == 0 || cits[c].Dead) continue;
                ushort wb = cits[c].m_workBuilding; if (wb == 0) continue;
                ushort hb = cits[c].m_homeBuilding;
                Commute cmt; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(c, out cmt);
                var row = new ResRow { Cit = c, Name = cm.GetCitizenName(c) ?? "市民", Age = age[Mathf.Clamp(Citizen.GetAgeGroup(cits[c].Age) == Citizen.AgeGroup.Child ? 0 : (int)Citizen.GetAgeGroup(cits[c].Age), 0, 4)],
                    Edu = edu[Mathf.Clamp((int)cits[c].EducationLevel, 0, 3)], Home = hb != 0 ? BN(hb) : "（无住所）", HomeD = hb != 0 ? BD(hb) : "", Work = BN(wb), WorkD = BD(wb),
                    Km = hb != 0 ? (bs[hb].m_position - bs[wb].m_position).magnitude / 1000f : 0f, Sec = has ? cmt.Sec : -1f, T = has ? cmt.T : null,
                    Mode = has ? Modes.Name[Modes.Main(cmt.T)] : "还没测到", Advice = has ? Modes.Advice(cmt) : "", Where = WorkState.Text(c, cits, insts), St = WorkState.Name[WorkState.Of(c, cits, insts)] };
                all.Add(row);
            }
            nextRefresh = Time.realtimeSinceStartup + 10f;
            Apply();
        }

        void Apply()
        {
            if (rowBtn.Count == 0) return;
            string q = filter != null ? (filter.text ?? "").Trim() : "";
            string mf = ModeFilter[modeIdx];
            view = all.FindAll(x =>
                (q.Length == 0 || x.Name.Contains(q) || x.Home.Contains(q) || x.Work.Contains(q) || x.HomeD.Contains(q) || x.WorkD.Contains(q)) &&
                (mf == "全部" || x.Mode == mf) && (!onlySlow || x.Sec > Settings.I.SlowSec) &&
            (stateIdx == 0 || x.St == WorkState.Name[stateIdx - 1]));
            Comparison<ResRow> cmp;
            switch (sortCol) { case 3: cmp = (a, b) => a.Km.CompareTo(b.Km); break; case 4: cmp = (a, b) => a.Sec.CompareTo(b.Sec); break; default: { int k = sortCol; cmp = (a, b) => string.CompareOrdinal(a.Key(k), b.Key(k)); break; } }
            view.Sort(desc ? (a, b) => cmp(b, a) : cmp);
            int pages = Mathf.Max(1, (view.Count + Rows - 1) / Rows); if (page >= pages) page = pages - 1;
            modeBtn.text = "方式：" + mf; slowBtn.text = "只看慢的：" + (onlySlow ? "开" : "关");
            stateBtn.text = "此刻：" + (stateIdx == 0 ? "全部" : WorkState.Name[stateIdx - 1]);
            var cnt = new int[WorkState.Name.Length]; foreach (var x in view) for (int z = 0; z < cnt.Length; z++) if (x.St == WorkState.Name[z]) cnt[z]++;
            for (int c = 0; c < headBtn.Count; c++) headBtn[c].text = Cols[c] + (c == sortCol ? (desc ? " ▼" : " ▲") : "");
            status.text = $"{view.Count}/{all.Count} 人　第 {page + 1}/{pages} 页｜工作中 {cnt[0]}　来上班 {cnt[1]}　下班中 {cnt[2]}　在家 {cnt[3]}";
            bool col = Settings.I.TableCollapsed;
            for (int i = 0; i < MaxRows; i++)
            {
                int k = page * Rows + i; bool show = !col && i < Rows && k < view.Count;
                rowBtn[i].isVisible = show; foreach (var l in rowCells[i]) l.isVisible = show;
                if (!show) continue;
                var x = view[k]; var cells = rowCells[i];
                cells[0].text = x.Name + "·" + x.Age; cells[1].text = x.Home + (x.HomeD.Length > 0 ? "（" + x.HomeD + "）" : "");
                cells[2].text = x.Work + (x.WorkD.Length > 0 ? "（" + x.WorkD + "）" : ""); cells[3].text = x.Km.ToString("0.0") + "km";
                cells[4].text = x.Sec < 0 ? "-" : x.Sec.ToString("0") + "秒"; cells[5].text = x.Mode; cells[6].text = x.Where;
                var colr = x.Sec > Settings.I.SlowSec ? new Color(1f, 0.65f, 0.45f) : Color.white; foreach (var l in cells) l.textColor = colr;
                rowBtn[i].tooltip = $"{x.Name}（{x.Age}，{x.Edu}）　{x.Home} → {x.Work}　{x.Km:0.0}km　{(x.Sec < 0 ? "通勤还没测到" : x.Sec.ToString("0") + " 秒 " + Modes.Describe(new Commute { T = x.T }))}　建议：{x.Advice}　（点击跳到他）";
            }
        }

        void Jump(int i)
        {
            int k = page * Rows + i; if (k >= view.Count) return;
            var cam = ToolsModifierControl.cameraController; if (cam == null) return;
            uint c = view[k].Cit; var cits = Singleton<CitizenManager>.instance.m_citizens.m_buffer; ushort ii = cits[c].m_instance;
            if (ii != 0) { var id = InstanceID.Empty; id.Citizen = c; cam.SetTarget(id, Singleton<CitizenManager>.instance.m_instances.m_buffer[ii].GetLastFramePosition(), true); return; }
            ushort b = cits[c].GetBuildingByLocation(); if (b == 0) b = cits[c].m_homeBuilding;
            if (b != 0) { var id = InstanceID.Empty; id.Building = b; cam.SetTarget(id, Singleton<BuildingManager>.instance.m_buildings.m_buffer[b].m_position, true); }
        }

        void Export()
        {
            try
            {
                var dir = Path.Combine(DataLocation.localApplicationData, "StaffRequired"); Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "residents_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
                Func<string, string> Q = v => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
                var sb = new StringBuilder("市民ID,姓名,年龄段,学历,住所,住所区,上班地点,上班区,直线距离km,最近通勤秒,主要方式,步行%,等车%,公共交通%,开车%,自行车%,出租车%,建议,此刻,此刻状态\r\n");
                foreach (var x in view)
                {
                    uint tot = 0; if (x.T != null) foreach (var t in x.T) tot += t; if (tot == 0) tot = 1;
                    Func<int, string> P = m => x.T == null ? "" : (x.T[m] * 100 / tot).ToString();
                    sb.Append(x.Cit).Append(',').Append(Q(x.Name)).Append(',').Append(Q(x.Age)).Append(',').Append(Q(x.Edu)).Append(',').Append(Q(x.Home)).Append(',').Append(Q(x.HomeD)).Append(',')
                      .Append(Q(x.Work)).Append(',').Append(Q(x.WorkD)).Append(',').Append(x.Km.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                      .Append(x.Sec < 0 ? "" : x.Sec.ToString("0", System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(Q(x.Mode)).Append(',')
                      .Append(P(0)).Append(',').Append(P(1)).Append(',').Append(P(2)).Append(',').Append(P(3)).Append(',').Append(P(4)).Append(',').Append(P(5)).Append(',')
                      .Append(Q(x.Advice)).Append(',').Append(Q(x.Where)).Append(',').Append(Q(x.St)).Append("\r\n");
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));   // 带 BOM，Excel 打开中文不乱码
                status.text = $"已导出 {view.Count} 行"; Debug.Log("[StaffRequired] 居民通勤表已导出：" + path);
            }
            catch (Exception e) { status.text = "导出失败"; Debug.LogWarning("[StaffRequired] 导出失败: " + e.Message); }
        }

        public override void Update()
        {
            base.Update();
            bool done; if (resize != null && resize.Update(out done)) { Layout(); Apply(); }
            if (resize != null) { resize.Update(out done); if (done) { Settings.I.TableW = width; Settings.I.TableH = height; Settings.Save(); } }
            if (isVisible && !Settings.I.TableCollapsed && Time.realtimeSinceStartup > nextRefresh && (filter == null || !filter.hasFocus)) Refresh();
        }
    }
}
