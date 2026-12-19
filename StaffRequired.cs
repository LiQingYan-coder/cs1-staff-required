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
    public class Mod : IUserMod
    {
        public string Name => "Staff Required 缺人停工 0.2.0";
        public string Description => "员工到不了岗，楼就开不了工：交通差、没公交，工厂和服务都会受影响。所有有岗位的建筑同一套标准，按类型可选。";

        public void OnEnabled() { Settings.Load(); HarmonyHelper.DoOnHarmonyReady(Patcher.PatchAll); }
        public void OnDisabled() { if (HarmonyHelper.IsHarmonyInstalled) Patcher.UnpatchAll(); }

        public void OnSettingsUI(UIHelperBase helper)
        {
            var s = Settings.I;
            var g = helper.AddGroup("缺人停工 设置（改完即时生效）");
            g.AddDropdown("员工怎么算", new[] { "在编：招到人就算", "到岗（绝对）：此刻在楼里才算（会大面积停工）", "到岗（对比全城平均）：员工来不了才扣（推荐）" },
                Mathf.Clamp(s.Mode, 0, 2), i => { s.Mode = i; Settings.Save(); });
            g.AddSlider("停工线：有效人手低于 %（0 = 永不停工；建议先 0 再逐步调高）", 0f, 90f, 1f, s.StopBelowPercent, v => { s.StopBelowPercent = v; Settings.Save(); });
            g.AddSlider("满效线：有效人手达到 % 才满效（默认 75）", 10f, 100f, 5f, s.FullAtPercent, v => { s.FullAtPercent = v; Settings.Save(); });
            g.AddCheckbox("停工时显示「缺工人」图标", s.ShowIcon, b => { s.ShowIcon = b; Settings.Save(); });
            var c = helper.AddGroup("哪些建筑适用（有岗位的都用同一套标准；没有岗位的设施不管）");
            for (int i = 0; i < Cats.Names.Length; i++)
            {
                int k = i;
                c.AddCheckbox(Cats.Names[i], s.CatOn[i], b => { s.CatOn[k] = b; Settings.Save(); });
            }
            var p = helper.AddGroup("员工面板（点开建筑时显示）");
            p.AddCheckbox("显示员工面板（服务建筑）", s.ShowPanel, b => { s.ShowPanel = b; Settings.Save(); });
            p.AddCheckbox("商业/工业/办公也显示（原版已有员工栏，这里多了到岗和通勤）", s.PanelPrivate, b => { s.PanelPrivate = b; Settings.Save(); });
            p.AddCheckbox("选中建筑时每 5 秒往日志写一行岗位诊断", s.LogSelected, b => { s.LogSelected = b; Settings.Save(); });
            p.AddButton("面板位置复位", () => { s.PanelX = 360f; s.PanelY = 120f; s.PanelCollapsed = false; Settings.Save(); InspectorPanel.ResetPos(); });
            p.AddButton("恢复全部默认值", () => { Settings.I = new Settings(); Settings.Save(); Debug.Log("[StaffRequired] 已恢复默认值，重开设置页可看到新数值"); });
            p.AddButton("把当前统计写进日志", () => Debug.Log(Stats.Summary(true)));
        }
    }

    public class Loading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode) { Stats.Reset(); InspectorPanel.Create(); }
        public override void OnLevelUnloading() { InspectorPanel.Destroy(); Stats.Reset(); }
    }

    public class Settings
    {
        public int Mode = 2;
        public float StopBelowPercent = 25f, FullAtPercent = 75f;
        public bool ShowIcon = true, ShowPanel = true, PanelPrivate = false, LogSelected = true, PanelCollapsed = false;
        public float PanelX = 360f, PanelY = 120f;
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
        public string Name; public int Cat, Wp, Hired, Present, Commuting; public float Eff, Att; public byte State; public float CommuteSec; public int CommuteN; public uint Frame;
        public int Wp0, Wp1, Wp2, Wp3, Ed0, Ed1, Ed2, Ed3;
    }

    public static class Core
    {
        static readonly uint[] commuteStart = new uint[CitizenManager.MAX_CITIZEN_COUNT];
        static readonly Dictionary<Type, FieldInfo[]> wpFields = new Dictionary<Type, FieldInfo[]>();
        public static float CityAtt = -1f;              // 全城平均到岗率（-1 = 还在标定）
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
                        if (loc == Citizen.Location.Work)
                        {
                            present++;
                            if (commuteStart[c] != 0) { float sec = (frame - commuteStart[c]) / 60f; if (sec > 0 && sec < 3600) { cSum += sec; cN++; } commuteStart[c] = 0; }
                        }
                        else if (loc == Citizen.Location.Moving)
                        {
                            ushort ii = cits[c].m_instance;
                            if (ii != 0 && insts[ii].m_targetBuilding == id) { commuting++; if (commuteStart[c] == 0) commuteStart[c] = frame; }
                            else commuteStart[c] = 0;
                        }
                        else commuteStart[c] = 0;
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
            float eff;
            switch (s.Mode)
            {
                case 0: eff = staffing; break;
                case 1: eff = Mathf.Clamp01(present / (float)wp); break;
                default: eff = staffing * (CityAtt <= 0f ? 1f : Mathf.Min(1f, att / Mathf.Max(CityAtt, 0.02f))); break;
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
                Eff = eff, Att = att, State = on ? state : (byte)3, CommuteSec = cN > 0 ? cSum / cN : 0f, CommuteN = cN, Frame = frame,
                Wp0 = l0, Wp1 = l1, Wp2 = l2, Wp3 = l3, Ed0 = e0, Ed1 = e1, Ed2 = e2, Ed3 = e3 });
            return factor;
        }

        public static void ClearIcons() { Array.Clear(ourIcon, 0, ourIcon.Length); }
    }

    // ---------------- 统计与日志 ----------------
    static class Stats
    {
        static readonly Dictionary<ushort, Rec> recs = new Dictionary<ushort, Rec>();
        static DateTime nextLog = DateTime.MinValue;
        static int errors;
        static readonly string[] StateName = { "正常", "降效", "停工", "未启用" };

        public static void Reset() { lock (recs) recs.Clear(); Core.CityAtt = -1f; Core.ClearIcons(); }
        public static bool TryGet(ushort id, out Rec r) { lock (recs) return recs.TryGetValue(id, out r); }
        public static void Put(ushort id, Rec r)
        {
            lock (recs) recs[id] = r;
            if (DateTime.Now >= nextLog) { nextLog = DateTime.Now.AddMinutes(2); Debug.Log(Summary(false)); }
        }
        public static void Error(Exception e) { if (errors++ < 5) Debug.LogWarning("[StaffRequired] 内部异常（来自游戏或其他 mod，已原样抛出）: " + e.GetType().Name + " " + e.Message); }

        public static string Line(ushort id, Rec r) =>
            $"{r.Name}（{Cats.Names[r.Cat].Split('（')[0]}）有效人手 {r.Eff * 100:0}% {StateName[r.State]}｜在编 {r.Hired}/{r.Wp} 到岗 {r.Present} 在路上 {r.Commuting}｜通勤 {(r.CommuteN > 0 ? r.CommuteSec.ToString("0") + " 秒" : "未测到")}";

        public static string Summary(bool all)
        {
            int[] n = new int[4]; var list = new List<KeyValuePair<ushort, Rec>>();
            lock (recs) foreach (var kv in recs) { n[kv.Value.State]++; list.Add(kv); }
            var s = Settings.I;
            var sb = new StringBuilder($"[StaffRequired] 统计：涉及 {list.Count} 栋，正常 {n[0]}，降效 {n[1]}，停工 {n[2]}，未启用类型 {n[3]}（口径={(s.Mode == 0 ? "在编" : s.Mode == 1 ? "到岗绝对" : "到岗对比全城")}，全城平均到岗率 {(Core.CityAtt < 0 ? "标定中" : (Core.CityAtt * 100).ToString("0") + "%")}，停工线 {s.StopBelowPercent}% / 满效线 {s.FullAtPercent}%）");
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
        float next, nextLog; ushort lastId;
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
            legend.text = "图例：有效人手 = 在编率 ×（本楼到岗率 ÷ 全城平均到岗率），低于停工线就停工。按住面板空白处可拖动。学历按员工本人统计（高学历可能顶低学历岗位）。";
            fixedParts.Add(drag); fixedParts.Add(title); fixedParts.Add(collapseBtn); fixedParts.Add(mini);
            ApplyCollapse();
        }

        void ClampOnScreen()
        {
            var v = GetUIView(); if (v == null) return;
            var res = v.GetScreenResolution();
            relativePosition = new Vector3(Mathf.Clamp(relativePosition.x, 0, Mathf.Max(0, res.x - 60)), Mathf.Clamp(relativePosition.y, 0, Mathf.Max(0, res.y - 40)));
        }

        void ApplyCollapse()
        {
            bool col = Settings.I.PanelCollapsed;
            body.isVisible = !col; legend.isVisible = !col; mini.isVisible = col;
            height = col ? CollapsedHeight : FullHeight; drag.height = height;
            collapseBtn.text = col ? "＋" : "－";
            ClampOnScreen();
        }

        public override void Update()
        {
            base.Update();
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
            sb.Append($"此刻：到岗 {r.Present}　在路上 {r.Commuting}　（本楼到岗率 {r.Att * 100:0}%，全城平均 {(Core.CityAtt < 0 ? "标定中" : (Core.CityAtt * 100).ToString("0") + "%")}）\n");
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
            if (Core.CityAtt > 0 && r.Hired > 0 && r.Att < Core.CityAtt * 0.5f) why.Add($"员工来不了：到岗率只有全城平均的 {r.Att / Core.CityAtt * 100:0}%{(r.CommuteN > 0 ? "，通勤 " + r.CommuteSec.ToString("0") + " 秒" : "")}，检查道路、公交");
            sb.Append("诊断：").Append(why.Count > 0 ? string.Join("；", why.ToArray()) : "没有发现问题");
            body.text = sb.ToString();
            if (s.LogSelected && (id != lastId || Time.realtimeSinceStartup >= nextLog))
            {
                lastId = id; nextLog = Time.realtimeSinceStartup + 5f;
                Debug.Log($"[StaffRequired] 岗位诊断：{Stats.Line(id, r)}｜岗位 {r.Wp0}/{r.Wp1}/{r.Wp2}/{r.Wp3} 在编学历 {r.Ed0}/{r.Ed1}/{r.Ed2}/{r.Ed3} 全城失业 {u0}/{u1}/{u2}/{u3}｜{string.Join("；", why.ToArray())}");
            }
        }
    }
}
