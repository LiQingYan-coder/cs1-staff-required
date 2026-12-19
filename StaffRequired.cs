// Staff Required 缺人停工 —— 城市天际线1 mod（2026-12-19，为本机 1.21.2-f5 写）
//
// 机制：服务/产业建筑每次 ProduceGoods（游戏每个模拟周期给建筑结算产出的地方）时，
//   人手比例 r = 有效员工 / 岗位数
//   r <  停工线  → finalProductionRate = 0（不出车、不收病人、不发电……），头顶挂原版"缺工人"图标
//   停工线 ≤ r < 满效线 → 产出按 r/满效线 线性打折
//   r ≥ 满效线 → 不干预
// 有效员工两种口径：在编（招到了就算，默认）/ 到岗（人此刻真的在楼里，硬核，配 Real Time 更有意义）
//
// 依赖：Harmony（CitiesHarmony）。只用 Prefix + Finalizer，不改游戏 IL。
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml.Serialization;
using CitiesHarmony.API;
using ColossalFramework;
using ColossalFramework.IO;
using HarmonyLib;
using ICities;
using UnityEngine;

namespace StaffRequired
{
    public class Mod : IUserMod
    {
        public string Name => "Staff Required 缺人停工 0.1.1";
        public string Description => "服务和产业建筑人手不够就降效，太少就停工。";

        public void OnEnabled()
        {
            Settings.Load();
            HarmonyHelper.DoOnHarmonyReady(Patcher.PatchAll);
        }

        public void OnDisabled()
        {
            if (HarmonyHelper.IsHarmonyInstalled) Patcher.UnpatchAll();
        }

        public void OnSettingsUI(UIHelperBase helper)
        {
            var s = Settings.Instance;
            var g = helper.AddGroup("缺人停工 设置（改完即时生效）");
            g.AddDropdown("员工怎么算", new[] { "在编：招到人就算（推荐）", "到岗：人此刻在楼里才算（硬核）" },
                s.CountPresentOnly ? 1 : 0, i => { s.CountPresentOnly = i == 1; Settings.Save(); });
            g.AddSlider("停工线：人手低于岗位的 %", 0f, 90f, 5f, s.StopBelowPercent,
                v => { s.StopBelowPercent = v; Settings.Save(); });
            g.AddSlider("满效线：人手达到岗位的 % 才满效", 10f, 100f, 5f, s.FullAtPercent,
                v => { s.FullAtPercent = v; Settings.Save(); });
            g.AddCheckbox("停工时显示\"缺工人\"图标", s.ShowIcon, b => { s.ShowIcon = b; Settings.Save(); });
            var c = helper.AddGroup("哪些建筑受影响");
            c.AddCheckbox("城市服务（医疗/消防/警察/教育/垃圾/水电/邮政/维护等）", s.Services, b => { s.Services = b; Settings.Save(); });
            c.AddCheckbox("产业（产业区、仓库、渔业、市场）", s.Industry, b => { s.Industry = b; Settings.Save(); });
            c.AddCheckbox("交通（车站、车库、货运站、机场、收费站）—— 停工会让线路断，慎开", s.Transport, b => { s.Transport = b; Settings.Save(); });
            c.AddCheckbox("其他（公园、地标、酒店、园区、赛事等）", s.Other, b => { s.Other = b; Settings.Save(); });
            g.AddSpace(10);
            g.AddButton("把当前统计写进日志", () => Debug.Log(Stats.Summary()));
            g.AddButton("把建筑岗位表写进日志（看哪些楼有人上班）", () => Debug.Log(Stats.TypeReport()));
        }
    }

    public class Settings
    {
        public bool CountPresentOnly = false;
        public float StopBelowPercent = 25f;
        public float FullAtPercent = 75f;
        public bool ShowIcon = true;
        public bool Services = true;
        public bool Industry = true;
        public bool Transport = false;
        public bool Other = false;

        public static Settings Instance = new Settings();
        static string FilePath => Path.Combine(DataLocation.localApplicationData, "StaffRequired.xml");

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    using (var r = new StreamReader(FilePath))
                        Instance = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(r);
            }
            catch (Exception e) { Debug.LogWarning("[StaffRequired] 读设置失败，用默认值: " + e.Message); Instance = new Settings(); }
        }

        public static void Save()
        {
            try { using (var w = new StreamWriter(FilePath)) new XmlSerializer(typeof(Settings)).Serialize(w, Instance); }
            catch (Exception e) { Debug.LogWarning("[StaffRequired] 存设置失败: " + e.Message); }
        }
    }

    enum Category { Services, Industry, Transport, Other }

    static class Patcher
    {
        const string Id = "kiro.staffrequired";
        static bool patched;
        internal static readonly Dictionary<Type, Category> Categories = new Dictionary<Type, Category>();

        static readonly HashSet<string> Industry = new HashSet<string> {
            "ExtractingFacilityAI","ProcessingFacilityAI","WarehouseAI","MainIndustryBuildingAI","UniqueFactoryAI",
            "FishingHarborAI","FishFarmAI","MarketAI" };
        static readonly HashSet<string> Transport = new HashSet<string> {
            "TransportStationAI","CargoStationAI","DepotAI","TaxiStandAI","CableCarStationAI","TollBoothAI",
            "AirportBuildingAI","AirportEntranceAI","AirportGateAI","AirportCargoGateAI","AirportAuxBuildingAI",
            "InternationalTradeBuildingAI" };
        static readonly HashSet<string> Other = new HashSet<string> {
            "ParkAI","ParkBuildingAI","ParkGateAI","MonumentAI","AnimalMonumentAI","ChirpwickCastleAI","EdenProjectAI",
            "HadronColliderAI","SpaceElevatorAI","TourBuildingAI","SaunaAI","HotelAI","RaceBuildingAI","RaceStandAI",
            "RaceStartBuildingAI","CampusBuildingAI","MainCampusBuildingAI","UniqueFacultyAI","BankOfficeAI",
            "StockExchangeAI","ServicePointAI","AuxiliaryBuildingAI","DoomsdayVaultAI","SpaceRadarAI" };

        static Category Classify(Type t)
        {
            for (var x = t; x != null && x != typeof(PlayerBuildingAI); x = x.BaseType)
            {
                if (Industry.Contains(x.Name)) return Category.Industry;
                if (Transport.Contains(x.Name)) return Category.Transport;
                if (Other.Contains(x.Name)) return Category.Other;
            }
            return Category.Services;
        }

        public static void PatchAll()
        {
            if (patched) return;
            var h = new Harmony(Id);
            var prefix = new HarmonyMethod(typeof(ProduceGoodsPatch).GetMethod("Prefix", BindingFlags.Static | BindingFlags.Public));
            var fin = new HarmonyMethod(typeof(ProduceGoodsPatch).GetMethod("Finalizer", BindingFlags.Static | BindingFlags.Public));
            int ok = 0, fail = 0;
            foreach (var t in typeof(PlayerBuildingAI).Assembly.GetTypes())
            {
                if (!t.IsSubclassOf(typeof(PlayerBuildingAI))) continue;
                var m = t.GetMethod("ProduceGoods", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                if (m == null) continue;
                Categories[t] = Classify(t);
                try { h.Patch(m, prefix, null, null, fin); ok++; }
                catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 {t.Name}: {e.Message}"); }
            }
            patched = true;
            Debug.Log($"[StaffRequired] Patching result: {(fail == 0 ? "Success" : "Partial")}，ProduceGoods 补丁 {ok} 个，失败 {fail} 个");
        }

        public static void UnpatchAll()
        {
            if (!patched) return;
            new Harmony(Id).UnpatchAll(Id);
            patched = false;
        }
    }

    public static class ProduceGoodsPatch
    {
        // 子类 ProduceGoods 常会 base.ProduceGoods(...)，父类也被补了 → 同一栋楼会进来两次，只打一次折
        [ThreadStatic] static ushort active;

        public static void Prefix(ushort buildingID, ref Building buildingData, ref int finalProductionRate,
                                  int aliveWorkerCount, int workPlaceCount, out bool __state)
        {
            __state = false;
            if (active == buildingID) return;
            active = buildingID; __state = true;

            var info = buildingData.Info;
            if (info == null || info.m_buildingAI == null) return;
            Stats.SeeType(info.m_buildingAI.GetType().Name, info.name, workPlaceCount);
            // 0 岗位 = 原版就没人上班（排水管、风车等），一律不管
            if (workPlaceCount <= 0 || finalProductionRate <= 0) return;
            Category cat;
            if (!Patcher.Categories.TryGetValue(info.m_buildingAI.GetType(), out cat)) return;
            var s = Settings.Instance;
            if ((cat == Category.Services && !s.Services) || (cat == Category.Industry && !s.Industry) ||
                (cat == Category.Transport && !s.Transport) || (cat == Category.Other && !s.Other)) return;

            int staff = s.CountPresentOnly ? CountPresent(buildingID, ref buildingData) : aliveWorkerCount;
            float r = staff / (float)workPlaceCount;
            float stop = s.StopBelowPercent / 100f, full = Mathf.Max(s.FullAtPercent / 100f, stop + 0.01f);
            var noWorkers = new Notification.ProblemStruct(Notification.Problem1.NoWorkers);

            if (r < stop)
            {
                finalProductionRate = 0;
                if (s.ShowIcon) buildingData.m_problems = Notification.AddProblems(buildingData.m_problems, noWorkers);
                Stats.Count(buildingID, 2, info.name, staff, workPlaceCount);
            }
            else
            {
                if (s.ShowIcon) buildingData.m_problems = Notification.RemoveProblems(buildingData.m_problems, noWorkers);
                if (r < full)
                {
                    finalProductionRate = Mathf.Max(1, Mathf.RoundToInt(finalProductionRate * (r / full)));
                    Stats.Count(buildingID, 1, info.name, staff, workPlaceCount);
                }
                else Stats.Count(buildingID, 0, info.name, staff, workPlaceCount);
            }
        }

        public static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) active = 0;
            if (__exception != null) Stats.Error(__exception);
            return __exception;
        }

        static int CountPresent(ushort buildingID, ref Building b)
        {
            var units = Singleton<CitizenManager>.instance.m_units.m_buffer;
            var cits = Singleton<CitizenManager>.instance.m_citizens.m_buffer;
            int n = 0, guard = 0;
            for (uint u = b.m_citizenUnits; u != 0 && guard++ < 524288; u = units[u].m_nextUnit)
            {
                if ((units[u].m_flags & CitizenUnit.Flags.Work) == 0) continue;
                n += Present(cits, units[u].m_citizen0, buildingID) + Present(cits, units[u].m_citizen1, buildingID)
                   + Present(cits, units[u].m_citizen2, buildingID) + Present(cits, units[u].m_citizen3, buildingID)
                   + Present(cits, units[u].m_citizen4, buildingID);
            }
            return n;
        }

        static int Present(Citizen[] cits, uint c, ushort buildingID)
        {
            if (c == 0) return 0;
            return !cits[c].Dead && cits[c].m_workBuilding == buildingID && cits[c].CurrentLocation == Citizen.Location.Work ? 1 : 0;
        }
    }

    static class Stats
    {
        // 每栋楼最近一次状态：0 正常 1 降效 2 停工
        static readonly Dictionary<ushort, byte> last = new Dictionary<ushort, byte>();
        static readonly Dictionary<ushort, string> detail = new Dictionary<ushort, string>();
        static readonly Dictionary<string, string> types = new Dictionary<string, string>();
        static DateTime nextLog = DateTime.MinValue;
        static int errors, reports;

        public static void SeeType(string ai, string prefab, int workPlaces)
        {
            string key = ai + "/" + prefab;
            lock (types) if (!types.ContainsKey(key)) types[key] = workPlaces.ToString();
        }

        public static void Count(ushort id, byte state, string name, int staff, int places)
        {
            lock (last) { last[id] = state; detail[id] = $"{name} 人手 {staff}/{places}"; }
            if (DateTime.Now >= nextLog) { nextLog = DateTime.Now.AddMinutes(2); Debug.Log(Summary()); if (reports++ < 2) Debug.Log(TypeReport()); }
        }

        public static void Error(Exception e)
        {
            if (errors++ < 5) Debug.LogWarning("[StaffRequired] ProduceGoods 内部异常（来自游戏或其他 mod，已原样抛出）: " + e.GetType().Name);
        }

        public static string Summary()
        {
            int ok = 0, slow = 0, stop = 0;
            var sb = new System.Text.StringBuilder();
            lock (last)
            {
                foreach (var kv in last)
                {
                    if (kv.Value == 2) stop++; else if (kv.Value == 1) slow++; else ok++;
                    if (kv.Value != 0 && stop + slow <= 40) sb.Append("\n   ").Append(kv.Value == 2 ? "停工 " : "降效 ").Append(detail[kv.Key]);
                }
            }
            var s = Settings.Instance;
            return $"[StaffRequired] 统计：涉及 {ok + slow + stop} 栋，正常 {ok}，降效 {slow}，停工 {stop}（口径={(s.CountPresentOnly ? "到岗" : "在编")}，停工线 {s.StopBelowPercent}% / 满效线 {s.FullAtPercent}%）" + sb;
        }

        public static string TypeReport()
        {
            var sb = new System.Text.StringBuilder("[StaffRequired] 建筑岗位表（AI类型/建筑名 = 岗位数；0 = 原版没人上班，本 mod 不管）：");
            lock (types) foreach (var kv in types) sb.Append("\n   ").Append(kv.Key).Append(" = ").Append(kv.Value);
            return sb.ToString();
        }
    }
}
