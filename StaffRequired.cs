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

        // 0.5.6 设置页横向分页（用户 2026-12-20：建筑类型清单放第一个横向菜单「生效清单」）。
        // 失败（拿不到面板）就返回 null，调用方退回原来的单页排版。
        public static UIHelperBase[] Tabs(UIHelperBase helper, params string[] names)
        {
            try
            {
                var root = (helper as UIHelper)?.self as UIComponent; if (root == null) return null;
                float w = Mathf.Max(600f, root.width - 20f);
                var strip = root.AddUIComponent<UITabstrip>(); strip.size = new Vector2(w, 34f);
                var cont = root.AddUIComponent<UITabContainer>(); cont.size = new Vector2(w, 1500f);
                strip.tabPages = cont;
                var res = new UIHelperBase[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    var b = strip.AddTab(names[i]);
                    b.normalBgSprite = "SubBarButtonBase"; b.hoveredBgSprite = "SubBarButtonBaseHovered"; b.pressedBgSprite = "SubBarButtonBasePressed";
                    b.focusedBgSprite = "SubBarButtonBaseFocused"; b.disabledBgSprite = "SubBarButtonBaseDisabled";
                    b.textScale = 0.9f; b.autoSize = false; b.size = new Vector2(Mathf.Min(140f, w / names.Length - 4f), 32f);
                    var page = cont.components.Count > i ? cont.components[i] as UIPanel : null;
                    if (page == null) return null;
                    page.size = new Vector2(w, cont.height);
                    page.autoLayout = true; page.autoLayoutDirection = LayoutDirection.Vertical; page.autoLayoutPadding = new RectOffset(0, 0, 4, 4);
                    res[i] = new UIHelper(page);
                }
                strip.selectedIndex = 0;
                // 0.5.8：用户截图六页叠在一起——容器没替我们隐藏非当前页。自己按选中的页切换显示
                var pages = new List<UIComponent>(); for (int i = 0; i < names.Length; i++) pages.Add(cont.components[i]);
                PropertyChangedEventHandler<int> show = (c, idx) => { for (int i = 0; i < pages.Count; i++) pages[i].isVisible = i == idx; };
                strip.eventSelectedIndexChanged += show;
                show(strip, 0);
                return res;
            }
            catch (Exception e) { Debug.LogWarning("[StaffRequired] 设置页分页失败，用单页: " + e.Message); return null; }
        }
    }

    public class Mod : IUserMod
    {
        public string Name => "Staff Required 缺人停工 0.7.1";
        public string Description => "员工到不了岗，楼就开不了工：交通差、没公交，工厂和服务都会受影响。所有有岗位的建筑同一套标准，按类型可选。";

        public void OnEnabled() { Settings.Load(); HarmonyHelper.DoOnHarmonyReady(Patcher.PatchAll); }
        public void OnDisabled() { if (HarmonyHelper.IsHarmonyInstalled) Patcher.UnpatchAll(); }

        // 0.5.6：设置页回调一律读写「当前」Settings.I。原来在 OnSettingsUI 开头把 Settings.I 存进局部变量 s，
        // 设置页在主菜单建好、进游戏后 Settings.I 被换成新对象，回调改的是旧对象、存盘写的是新对象 → 第一次点不生效（用户 2026-12-20）
        static Settings s => Settings.I;

        public void OnSettingsUI(UIHelperBase helper)
        {
            var T = UIx.Tabs(helper, "生效清单", "停工规则", "就近工作", "通勤太远", "交通", "面板");   // 0.7.0 加「通勤太远」   // 0.6.5 删掉「城市服务排班」页（0.6.3 已取消排班）
            UIHelperBase H(int i) => T != null ? T[i] : helper;
            var g = H(1).AddGroup("缺人停工 设置（改完即时生效）");
            UIx.Slider(g, "一天变慢几倍（钟点和日历一起变慢，车和人的速度不变；同样的路花的游戏小时变成 1/倍数；1 = 原版，默认 2）", 1f, 8f, 0.5f, s.DaySlow, v => { s.DaySlow = v; Settings.Save(); });
            // 「平均」：一天来「岗位数 × 平均」人次就全天营业；每人续 24 ÷ (岗位数 × 平均) 小时。分母是能招的岗位数，不是已招到的人。
            //   标签里的「30 岗每人续几小时」按打开设置页时的值算，改完重开设置页会刷新；实时数看统计日志「续时实测」一行
            // 0.6.10（用户 2026-12-25 定名「每人续航」）：滑块显示 N = 100 ÷ 达标线%，进 1 人 = 给 1 个岗位续 N 天；内部仍存 CreditTargetPct，旧设置不用迁移
            string Ex(float n) => $"现在续航 {n:0} 岗位天：30 岗的楼进 1 人续 {n * 24f / 30f:0.#} 小时（一天要来 {30f / n:0.#} 人次），4 岗的楼进 1 人续 {n * 24f / 4f:0.#} 小时";
            float nNow = 100f / Mathf.Clamp(s.CreditTargetPct, 1f, 100f);
            UIx.Slider(g, "每人续航(岗位·天)（进 1 人 = 给 1 个岗位续 N 天，全楼续 N 天 ÷ 岗位数。\n楼的「营业余量」每过 1 游戏小时减 1，减到 0 就停工。\n续航越长越宽松，越短越容易停工。默认 20，所有建筑同一个。\n" + Ex(nNow) + "）", 1f, 100f, 1f, nNow, v => { s.CreditTargetPct = 100f / Mathf.Max(1f, v); Settings.Save(); });
            UIx.Slider(g, "余量最多攒几小时（人来得再多，余量也只存到这么多；之后一个人都不来，最多再开这么久就停。\n小楼进 1 人就续得比它长时，按进 1 人的时长算。默认 24）", 6f, 72f, 6f, s.PrivCreditCap, v => { s.PrivCreditCap = v; Settings.Save(); });
            UIx.Check(g, "停工时显示「缺工人」图标", s.ShowIcon, b => { s.ShowIcon = b; Settings.Save(); });
            var car = H(4).AddGroup("私家车拥有率（原版只有少数人有车：成年人 20%；每人按市民编号固定，改了立即生效）");
            string[] ages = { "儿童", "青少年", "青年", "成年人", "老人" };
            for (int i = 0; i < 5; i++)
            {
                int k = i;
                UIx.Slider(car, $"{ages[i]}有私家车的几率 %（原版 {Settings.CarVanilla[i]:0}；注意原版先判自行车，抽中骑车的人不开车）", 0f, 100f, 1f, s.CarPct[i], v => { s.CarPct[k] = v; Settings.Save(); });
            }
            car.AddButton("私家车几率恢复原版", () => { s.CarPct = (float[])Settings.CarVanilla.Clone(); Settings.Save(); Debug.Log("[StaffRequired] 私家车几率已恢复原版，重开设置页可看到新数值"); });
            var jh = H(2).AddGroup("就近工作（原版找工作时距离只算一点点，人有了工作就一辈子不换，常见城东住城西上班）");
            UIx.Slider(jh, "找工作时距离的分量 ×（1 = 原版；默认 10：3 公里外的空岗打分只剩约 1/10，附近有空岗就先配附近的）", 1f, 30f, 1f, s.JobDistWeight, v => { s.JobDistWeight = v; Settings.Save(); });
            UIx.Check(jh, "住得远的员工，家附近有同学历的空岗时辞职改去近处（在家时才换，不会半路走人）", s.JobHopOn, b => { s.JobHopOn = b; Settings.Save(); });
            UIx.Slider(jh, "家到单位直线超过多少公里才考虑换（默认 3）", 1f, 10f, 0.5f, s.JobHopKm, v => { s.JobHopKm = v; Settings.Save(); });
            UIx.Slider(jh, "附近的空岗至少要近多少 % 才换（默认 40：原来 5 公里，新岗位要在 3 公里内）", 10f, 90f, 5f, s.JobHopGain, v => { s.JobHopGain = v; Settings.Save(); });
            UIx.Slider(jh, "同一个人换过之后，几个游戏日内不再换（默认 3）", 1f, 30f, 1f, s.JobHopCooldownDays, v => { s.JobHopCooldownDays = v; Settings.Save(); });
            UIx.Slider(jh, "全城每游戏小时最多换几个人（防止一下走光，楼直接停工；默认 30）", 1f, 200f, 1f, s.JobHopPerHour, v => { s.JobHopPerHour = v; Settings.Save(); });
            var c = H(0).AddGroup("哪些建筑适用（有岗位的都用同一套标准；没有岗位的设施不管）");
            for (int i = 0; i < Cats.Names.Length; i++)
            {
                int k = i;
                UIx.Check(c, Cats.Names[i], s.CatOn[i], b => { s.CatOn[k] = b; Settings.Save(); });
            }
            var p = H(5).AddGroup("员工面板（点开建筑时显示）");
        // 0.7.0 通勤太远就辞职/搬家（用户 2026-12-25 同意开做；设计见事项 docs\设计草案_通勤太远辞职搬家_20261225.md）
            var cqg = H(3).AddGroup("通勤太远就辞职/搬家（默认关；关着时只计天数、不处理）");
            UIx.Check(cqg, "启用（单程通勤连续几天太远，就辞职找近的工作；找不到就搬走）", s.CqOn, b => { s.CqOn = b; Settings.Save(); });
            UIx.Slider(cqg, "单程超过几游戏小时算太远（已按「一天变慢」换算成游戏小时；默认 4）", 1f, 12f, 0.5f, s.CqHours, v => { s.CqHours = v; Settings.Save(); });
            UIx.Slider(cqg, "同时要比全城平均长几倍（1 = 不比；防止全城本来就慢时大家一起走；默认 1.5）", 1f, 3f, 0.1f, s.CqCityRatio, v => { s.CqCityRatio = v; Settings.Save(); });
            UIx.Slider(cqg, "连续几天太远才考虑（只数真去上班的日子；当天有一次不远就清零；默认 3）", 1f, 14f, 1f, s.CqDays, v => { s.CqDays = v; Settings.Save(); });
            UIx.Slider(cqg, "到天数后真的走的几率 %（没抽中就重新数；默认 50）", 0f, 100f, 5f, s.CqPct, v => { s.CqPct = v; Settings.Save(); });
            UIx.Check(cqg, "上班半路放弃的那次也算（按走了多久算；默认开）", s.CqCountBroken, b => { s.CqCountBroken = b; Settings.Save(); });
            UIx.Check(cqg, "家附近有同学历的空岗才辞职（没有就直接搬走；默认开）", s.CqNeedVacancy, b => { s.CqNeedVacancy = b; Settings.Save(); });
            UIx.Slider(cqg, "「家附近」是几公里内（直线；默认 2）", 0.5f, 5f, 0.5f, s.CqVacKm, v => { s.CqVacKm = v; Settings.Save(); });
            UIx.Slider(cqg, "辞职后几个游戏日找不到工作就搬走（默认 5）", 1f, 30f, 1f, s.CqSeekDays, v => { s.CqSeekDays = v; Settings.Save(); });
            UIx.Slider(cqg, "因为通勤最多换几次工作，再远就搬走（默认 2）", 1f, 5f, 1f, s.CqMaxQuits, v => { s.CqMaxQuits = v; Settings.Save(); });
            UIx.Slider(cqg, "搬走时离开城市的几率 %（其余在城里换住处；默认 50）", 0f, 100f, 5f, s.CqLeavePct, v => { s.CqLeavePct = v; Settings.Save(); });
            UIx.Slider(cqg, "换住处几天还没搬成就离开城市（默认 5）", 1f, 30f, 1f, s.CqForceLeaveDays, v => { s.CqForceLeaveDays = v; Settings.Save(); });
            UIx.Check(cqg, "户主（家里的大人）搬走时整户一起走（关掉只走他一人；默认开）", s.CqWholeFamily, b => { s.CqWholeFamily = b; Settings.Save(); });
            var cqk = H(3).AddGroup("防连锁（人走了楼停工、楼停工又逼人走）");
            UIx.Slider(cqk, "单位在编人数低于岗位的 % 时，员工不走（单位已停工也不走；默认 50）", 0f, 100f, 5f, s.CqMinStaffPct, v => { s.CqMinStaffPct = v; Settings.Save(); });
            UIx.Slider(cqk, "全城每游戏小时最多辞职几人（默认 20）", 1f, 200f, 1f, s.CqQuitPerHour, v => { s.CqQuitPerHour = v; Settings.Save(); });
            UIx.Slider(cqk, "全城每游戏小时最多搬走几人（默认 10）", 1f, 100f, 1f, s.CqMovePerHour, v => { s.CqMovePerHour = v; Settings.Save(); });
            UIx.Slider(cqk, "因通勤辞职、还没找到工作的人超过全城员工的 % 时暂停（默认 10）", 1f, 30f, 1f, s.CqMaxJoblessPct, v => { s.CqMaxJoblessPct = v; Settings.Save(); });
            UIx.Slider(cqk, "处理过的人几个游戏日内不再判（默认 5）", 1f, 30f, 1f, s.CqCooldownDays, v => { s.CqCooldownDays = v; Settings.Save(); });
            cqk.AddButton("本页恢复默认", () => { var cqd = new Settings(); s.CqOn = cqd.CqOn; s.CqHours = cqd.CqHours; s.CqCityRatio = cqd.CqCityRatio; s.CqDays = cqd.CqDays; s.CqPct = cqd.CqPct; s.CqCountBroken = cqd.CqCountBroken; s.CqNeedVacancy = cqd.CqNeedVacancy; s.CqVacKm = cqd.CqVacKm; s.CqSeekDays = cqd.CqSeekDays; s.CqMaxQuits = cqd.CqMaxQuits; s.CqLeavePct = cqd.CqLeavePct; s.CqForceLeaveDays = cqd.CqForceLeaveDays; s.CqWholeFamily = cqd.CqWholeFamily; s.CqMinStaffPct = cqd.CqMinStaffPct; s.CqQuitPerHour = cqd.CqQuitPerHour; s.CqMovePerHour = cqd.CqMovePerHour; s.CqMaxJoblessPct = cqd.CqMaxJoblessPct; s.CqCooldownDays = cqd.CqCooldownDays; Settings.Save(); Debug.Log("[StaffRequired] 「通勤太远」页已恢复默认，重开设置页可看到新数值"); });
            cqk.AddButton("把「通勤太远」统计写进日志", () => Debug.Log(CommuteQuit.Summary()));
            UIx.Check(p, "显示员工面板（服务建筑）", s.ShowPanel, b => { s.ShowPanel = b; Settings.Save(); });
            UIx.Check(p, "商业/工业/办公也显示（原版已有员工栏，这里多了到岗和通勤）", s.PanelPrivate, b => { s.PanelPrivate = b; Settings.Save(); });
            UIx.Check(p, "逐人追踪选中建筑的员工（出门结果、寻路失败、状态变化，写到 StaffTrace 文件夹，不进游戏日志）", s.TraceOn, b => { s.TraceOn = b; Settings.Save(); });
            UIx.Check(p, "选中建筑时每 5 秒往日志写一行岗位诊断", s.LogSelected, b => { s.LogSelected = b; Settings.Save(); });
            UIx.Slider(p, $"通勤超过多少秒算慢（这里的「秒」= 模拟帧 ÷ 60；按现在「一天变慢 ×{DaySlow.K:0.#}」，1 游戏小时 ≈ {45.5f * DaySlow.K:0} 秒，默认 60 ≈ {60f / (45.5f * DaySlow.K):0.#} 游戏小时）", 10f, 600f, 5f, s.SlowSec, v => { s.SlowSec = v; Settings.Save(); });
            UIx.Slider(p, "开车每公里超过多少秒才算堵（低于它说明车速正常，时间花在走到车、停车上；默认 150）", 30f, 600f, 10f, s.CarJamSecPerKm, v => { s.CarJamSecPerKm = v; Settings.Save(); });
            UIx.Slider(p, "建议骑自行车的距离上限（公里，家到单位直线）", 0.5f, 6f, 0.25f, s.BikeKm, v => { s.BikeKm = v; Settings.Save(); });
            UIx.Slider(p, "等车占通勤时间超过 % 就提示「班次不够」", 10f, 90f, 5f, s.WaitShare, v => { s.WaitShare = v; Settings.Save(); });
            p.AddButton("面板位置和大小复位", () => { s.PanelX = 360f; s.PanelY = 120f; s.PanelW = 380f; s.PanelH = 360f; s.TableX = 420f; s.TableY = 80f; s.TableW = 900f; s.TableH = 560f; s.PanelCollapsed = false; s.TableCollapsed = false; Settings.Save(); InspectorPanel.ResetPos(); });
            p.AddButton("恢复全部默认值", () => { Settings.I = new Settings { SettingsVersion = Settings.Current }; Settings.Save(); Debug.Log("[StaffRequired] 已恢复默认值，重开设置页可看到新数值"); });
            p.AddButton("打开居民通勤表（Ctrl+Shift+C）", () => TablePanel.Toggle());
            p.AddButton("把当前统计写进日志", () => Debug.Log(Stats.Summary(true)));
            p.AddButton("把选中建筑所有员工的通勤写进日志", () => Debug.Log(Stats.CommuteDump()));
        }
    }

    public class Loading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode) { Stats.Reset(); Transit.Reset(); JobHop.Reset(); CommuteQuit.Reset(); ZBridge.Reset(); PathFail.Reset(); CommuteBreak.Reset(); InspectorPanel.Create(); Experiment.Start(); TablePanel.Create(); }
        public override void OnLevelUnloading() { CitTrace.Close(); Experiment.On = false; InspectorPanel.Destroy(); TablePanel.Destroy(); Stats.Reset(); CommuteQuit.Reset(); }
    }

    public class Settings
    {
        public int Mode = 1;
        public float StopBelowPercent = 5f, FullAtPercent = 10f;          // 商业/工业/办公（原版作息）
        public float SvcStop = 20f, SvcFull = 60f, MaxBudget = 150f;       // 城市服务（按本班岗位算）；人多 = 等效预算，上限同原版 150%
        public bool Bonus = true, ShiftOn = false;   // 0.6.3 起默认关：用户 2026-12-21「三班倒取消，统一用小人默认的上班时间」
        public int Shifts = 3;
        public float ShiftStart = 6f, LeadDefault = 3f, LeadMax = 10f, CarJamSecPerKm = 150f;
        // 0.4.1 私家车拥有率（%，按年龄段：儿童/青少年/青年/成年/老人）；默认 = 原版 GetCarProbability(AgeGroup) 的值（反汇编核过）
        public float[] CarPct = { 0f, 5f, 15f, 20f, 10f };
        public static readonly float[] CarVanilla = { 0f, 5f, 15f, 20f, 10f };
        public bool ShowIcon = true, ShowPanel = true, PanelPrivate = false, LogSelected = true, PanelCollapsed = false;
        public float PanelX = 360f, PanelY = 120f, SlowSec = 60f, BikeKm = 2f, WaitShare = 40f, NoBusFrames = 600f;
        public bool GiveUpNoBus = false,   // 0.6.4 起不用（原版自己会放弃），字段留着兼容旧设置文件
            RequireLongCommute = true, TableCollapsed = false;
        public float MinCityAtt = 15f, AttTolerance = 60f, AttSmooth = 15f, TableX = 420f, TableY = 80f, TableW = 900f, TableH = 560f, PanelW = 380f, PanelH = 360f;
        public bool[] CatOn = AllOn();
        // 0.5.0 就近工作（用户 2026-12-20 09:53 定：做「距离分量」和「就近跳槽」，不做硬半径）
        public float JobDistWeight = 10f, JobHopKm = 3f, JobHopGain = 40f, JobHopCooldownDays = 3f, JobHopPerHour = 30f;
        public bool JobHopOn = true;
        public bool TraceOn = true;   // 0.5.7 逐人追踪
        // 0.5.11 人走后的余量：按最近 N 游戏小时平均在岗人数（0 = 关，只看此刻）；默认只用于商业/工业/办公
        public float WindowHours = 12f; public bool WindowServices = false;   // 0.5.12 默认 12：白天上班攒的余量能撑过夜（用户：商业/工业白天忙、晚上靠余量续，形成早晚高峰）
        public float DaySlow = 2f;   // 0.5.12 一天变慢几倍（1 = 原版）
        // 0.6.0（用户 2026-12-21「小人在楼里时间很短、上下班时间很长，按此刻到岗算就光上下班了」）：
        //   商业/工业/办公改成「来一人续一段」：员工每进楼一次，楼的余量 + 一段时间；余量 > 0 或楼里有人 = 正常营业，余量耗光才停工。
        //   每人续多久 = 基准 ÷ 岗位数，夹在 [最短, 最长] 之间：楼越小，一个人续得越久。基准 48 = 一天来「岗位数的一半」人次就能全天开。
        public bool PrivCredit = true;
        public float PrivCreditBase = 48f, PrivCreditMin = 1f, PrivCreditMax = 12f, PrivCreditCap = 24f, PrivCreditStart = 12f;   // Base/Min/Max 0.6.1 起不用，留着兼容旧设置文件
        // 0.6.1（用户 2026-12-21「交通拥堵对所有建筑都要一样，不能小店都倒闭或大店都倒闭，包括电力，重做一套」）：
        //   所有建筑同一条：每进楼一人续 24 ÷ (岗位数 × 目标比例) 小时，不设上下限 → 一天来「岗位数 × 目标比例」人次就正好全天营业，和楼大小无关。
        //   城市服务另按最近 24 小时进楼人次 ÷ (岗位数 × 目标比例) 给人多加成（最高等效预算 MaxBudget）。
        public float CreditTargetPct = 5f;   // 「平均」：用户 2026-12-21「30 个岗位平均一天来 3 个人就续一整天」
        public bool CreditServices = true;
        // 0.6.2（用户 2026-12-21「三班倒的一人续 8 小时；老百姓的楼单班、一个人可能两天才上一次班，来一次要能续两天；
        //   商业/工业/办公/三班倒 各开一个口子，我一边玩一边测」）：平均 = 宽容度 ÷ 正常几天来一次。
        //   三班倒：每人每天一班 × 宽容 10% = 10%（30 岗每人续 8 小时）；老百姓的楼：两天一次 × 10% = 5%（30 岗每人续 16 小时）
        public float AvgCom = 5f, AvgInd = 5f, AvgOff = 5f, AvgShift = 10f, AvgOther = 10f;
        // 0.7.0 通勤太远就辞职/搬家（Cq = Commute Quit）；默认关
        public bool CqOn = false, CqCountBroken = true, CqNeedVacancy = true, CqWholeFamily = true;
        public float CqHours = 4f, CqCityRatio = 1.5f, CqDays = 3f, CqPct = 50f, CqVacKm = 2f, CqSeekDays = 5f, CqMaxQuits = 2f, CqLeavePct = 50f, CqForceLeaveDays = 5f,
            CqMinStaffPct = 50f, CqQuitPerHour = 20f, CqMovePerHour = 10f, CqMaxJoblessPct = 10f, CqCooldownDays = 5f;
        public int SettingsVersion = 0;
        public const int Current = 9;   // 0.6.5：「恢复默认值」要直接标成最新版本，否则下次启动迁移重跑、盖掉用户之后改的值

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
            if (I.CarPct == null || I.CarPct.Length != 5) I.CarPct = (float[])CarVanilla.Clone();
            if (I.SettingsVersion < 2)
            {
                // 0.1.x → 0.2.0：旧的「到岗」勾选换成新的「到岗（对比全城平均）」；旧的四大类开关作废，所有类型默认都开（同一套标准）
                I.Mode = raw.Contains("<CountPresentOnly>true") ? 2 : raw.Contains("<CountPresentOnly>false") ? 0 : 2;
                I.CatOn = AllOn();
                I.SettingsVersion = 2;
                Debug.Log($"[StaffRequired] 设置迁移到 0.2.0：口径={I.Mode}，所有建筑类型启用；停工线保留 {I.StopBelowPercent}%");
                Save();
            }
            if (I.SettingsVersion < 3)
            {
                // 0.4.0（用户 2026-12-19 22:58 定）：改用到岗·绝对；商业/工业/办公 5% 起降效、10% 满载；城市服务排班，按本班岗位算
                I.Mode = 1; I.StopBelowPercent = 5f; I.FullAtPercent = 10f;
                I.SvcStop = 20f; I.SvcFull = 60f; I.MaxBudget = 150f; I.Bonus = true; I.ShiftOn = true; I.Shifts = 3;
                I.SettingsVersion = 3;
                Debug.Log("[StaffRequired] 设置迁移到 0.4.0：口径=到岗·绝对；商业工业办公 停工 5% / 满效 10%；城市服务三班倒，停工 20% / 满效 60%，人多最高等效预算 150%");
                Save();
            }
            if (I.SettingsVersion < 4)
            {
                // 0.5.0：新字段在旧文件里没有，XmlSerializer 保留字段初始值 = 默认值；这里只记版本、写日志
                I.SettingsVersion = 4;
                Debug.Log($"[StaffRequired] 设置迁移到 0.5.0：就近工作 开，距离分量 ×{I.JobDistWeight:0}，超过 {I.JobHopKm:0.#} 公里且附近空岗近 {I.JobHopGain:0}% 才换，冷却 {I.JobHopCooldownDays:0} 天，每小时最多 {I.JobHopPerHour:0} 人");
                Save();
            }
            if (I.SettingsVersion < 5)
            {
                // 0.5.12：余量默认 8 → 12 小时（撑过夜）；新增一天变慢，默认 2 倍
                if (Mathf.Approximately(I.WindowHours, 8f)) I.WindowHours = 12f;
                I.SettingsVersion = 5;
                Debug.Log($"[StaffRequired] 设置迁移到 0.5.12：人走后余量 {I.WindowHours:0} 小时，一天变慢 ×{I.DaySlow:0.#}");
                Save();
            }
            if (I.SettingsVersion < 6)
            {
                // 0.6.0：新字段在旧文件里没有 = 字段初始值（来一人续一段 开）
                I.SettingsVersion = 6;
                Save();
            }
            if (I.SettingsVersion < 9)
            {
                // 0.6.3：取消三班倒，所有建筑一个「平均」，默认 5%（30 岗每人续 16 小时）。
                // 0.6.5 修：原来版本号只在 <7 时才改成 9 并存盘，7/8 版的设置每次启动都被重置成 5%（用户改的「平均」不保留）
                I.ShiftOn = false; I.CreditTargetPct = 5f; I.SettingsVersion = 9;
                Debug.Log($"[StaffRequired] 设置迁移到 0.6.3：三班倒关，所有建筑 来一人续 24÷(岗位数×{I.CreditTargetPct:0}%) 小时");
                Save();
            }
            I.ShiftOn = false;   // 0.6.5 排班页已删，没有开关可开；丧尸「红色警报」不走这个开关
            // 0.6.7（用户 2026-12-22「旧规则以及触发旧规则的开关都删掉，目前这个机制挺好」）：口径、来一人续一段、城市服务也续 三个开关从设置页删了，这里恒定；字段留着兼容旧设置文件
            I.Mode = 1; I.PrivCredit = true; I.CreditServices = true;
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
            // 0.4.0 城市服务排班：ResidentAI.UpdateLocation（私有、非虚，签名 (uint citizenID, ref Citizen data)，2026-12-19 反汇编核过）
            try
            {
                var ul = typeof(ResidentAI).GetMethod("UpdateLocation", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(uint), typeof(Citizen).MakeByRefType() }, null);
                if (ul == null) throw new Exception("找不到 ResidentAI.UpdateLocation");
                h.Patch(ul, HM(nameof(LocPrefix)), null, null, HM(nameof(LocFinalizer)));
                ok++;
            }
            catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 排班: {e.Message}"); }
            // 0.4.2 停工的楼也要能来上班：HumanAI.StartMoving(uint, ref Citizen, ushort source, ushort target) 开头要求目标楼带 Active 标志
            // （2026-12-20 反汇编核过：IL_0032 and 131072 = Building.Flags.Active，不带就 return false）。停工 → Active 被清 → 谁都出不了门 → 永远停工。
            try
            {
                var sm = typeof(HumanAI).GetMethod("StartMoving", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(uint), typeof(Citizen).MakeByRefType(), typeof(ushort), typeof(ushort) }, null);
                if (sm == null) throw new Exception("找不到 HumanAI.StartMoving(uint, ref Citizen, ushort, ushort)");
                h.Patch(sm, HM(nameof(MovePrefix)), HM(nameof(MovePostfix)), null, HM(nameof(MoveFinalizer)));
                ok++;
            }
            catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 停工楼上班: {e.Message}"); }
            // 0.5.0 找工作时距离分量：TransferManager.GetDistanceMultiplier（私有静态，2026-12-20 反汇编核过 Worker0–3 返回 1E-07）
            try
            {
                var dm = typeof(TransferManager).GetMethod("GetDistanceMultiplier", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(TransferManager.TransferReason) }, null);
                if (dm == null) throw new Exception("找不到 TransferManager.GetDistanceMultiplier");
                h.Patch(dm, null, HM(nameof(DistPostfix)));
                ok++;
            }
            catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 找工作距离: {e.Message}"); }
            // 0.5.3 上班寻路失败统计
            try
            {
                var pfm = typeof(HumanAI).GetMethod("PathfindFailure", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(ushort), typeof(CitizenInstance).MakeByRefType() }, null);
                var ipm = typeof(CitizenAI).GetMethod("InvalidPath", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(ushort), typeof(CitizenInstance).MakeByRefType() }, null);
                if (pfm == null || ipm == null) throw new Exception("找不到 HumanAI.PathfindFailure / CitizenAI.InvalidPath");
                h.Patch(pfm, HM(nameof(PfPrefix))); h.Patch(ipm, HM(nameof(IpPrefix)));
                ok += 2;
            }
            catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 寻路失败统计: {e.Message}"); }
            // 0.5.8 停工楼不清人：PlayerBuildingAI.SimulationStep 对没有 Active 的楼调 CommonBuildingAI.EmptyBuilding(id, ref data, Created, false)
            // 把所有人（包括正在来上班的）送走（2026-12-20 反汇编核过 IL_0150–IL_0178；实验日志：刘大妈出门 184 帧后被改道回家）
            try
            {
                var em = typeof(CommonBuildingAI).GetMethod("EmptyBuilding", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(ushort), typeof(Building).MakeByRefType(), typeof(CitizenUnit.Flags), typeof(bool) }, null);
                if (em == null) throw new Exception("找不到 CommonBuildingAI.EmptyBuilding");
                emptyMi = em;
                h.Patch(em, HM(nameof(EmptyPrefix)));
                ok++;
            }
            catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 停工楼不清人: {e.Message}"); }
            // 0.4.1 私家车拥有率：ResidentAI.GetCarProbability 两个重载（(AgeGroup) 和 (ushort, ref CitizenInstance, AgeGroup)，后者调前者；都补，结果一样）
            foreach (var cm in typeof(ResidentAI).GetMethods(DF))
            {
                if (cm.Name != "GetCarProbability") continue;
                try { h.Patch(cm, null, HM(nameof(CarPostfix))); ok++; }
                catch (Exception e) { fail++; Debug.LogWarning($"[StaffRequired] 补丁失败 私家车几率: {e.Message}"); }
            }
            patched = true;
            Debug.Log($"[StaffRequired] Patching result: {(fail == 0 ? "Success" : "Partial")}，补丁 {ok} 个，失败 {fail} 个");
        }

        public static void UnpatchAll() { if (patched) { new Harmony(Id).UnpatchAll(Id); patched = false; } }

        [ThreadStatic] static ushort activeService;
        static void ProducePrefix(ushort buildingID, ref Building buildingData, int productionRate, ref int finalProductionRate, int aliveWorkerCount, int workPlaceCount, out bool __state)
        {
            __state = false;
            if (activeService == buildingID) return;   // 子类调 base：只处理一次
            activeService = buildingID; __state = true;
            if (workPlaceCount <= 0) return;           // 没有岗位的设施不管
            var info = buildingData.Info; if (info == null || info.m_buildingAI == null) return;
            int cat = Cats.Of(info.m_buildingAI.GetType());
            float att = Core.Evaluate(buildingID, ref buildingData, info, cat, workPlaceCount, aliveWorkerCount);   // 等效预算 %
            if (Mathf.Approximately(att, 100f) || finalProductionRate <= 0) return;
            if (att <= 0f) { finalProductionRate = 0; return; }
            // 人手当预算用：和玩家实际预算相乘，再走原版曲线；比值乘到原版算好的产出上（保留原版其他修正）
            float real = 100f; var pa = info.m_buildingAI as PlayerBuildingAI; if (pa != null) { try { real = pa.GetBudget(buildingID, ref buildingData); } catch { } }
            real = Mathf.Clamp(real, 1f, 150f);
            float ratio = Core.Curve(Mathf.Min(150f, real * att / 100f)) / Mathf.Max(1f, Core.Curve(real));
            int v = Mathf.RoundToInt(finalProductionRate * ratio);
            int ceil = Mathf.Max(finalProductionRate, productionRate * 125 / 100);   // 不超过原版能达到的最高产出（预算 150% = 125%）
            finalProductionRate = Mathf.Clamp(v, 1, ceil);
        }
        static Exception ProduceFinalizer(Exception __exception, bool __state)
        {
            if (__state) activeService = 0;
            if (__exception != null) Stats.Error(__exception);
            return __exception;
        }

        static void CarPostfix(Citizen.AgeGroup ageGroup, ref int __result)
        {
            var p = Settings.I.CarPct; int i = (int)ageGroup;
            if (p != null && i >= 0 && i < p.Length) __result = Mathf.Clamp(Mathf.RoundToInt(p[i]), 0, 100);
        }

        // ---- 排班 ----
        // 只接管「去上班 / 下班回家」这两个决定；死亡、生病、被捕、疏散、搬入、学生、路上、车上的情况一律交还原版。
        // 不在班时，临时把 m_workBuilding 藏成 0 再让原版跑（原版在家/外出分支只在「去上班」那一处读它，死亡分支我们不进），跑完复原。
        static bool LocPrefix(ResidentAI __instance, uint citizenID, ref Citizen data, out ushort __state)
        {
            __state = 0;
            try
            {
                var s = Settings.I;
                ushort wb = data.m_workBuilding; if (wb == 0 || data.m_homeBuilding == 0) return true;
                bool alert = ZBridge.RedAlert;   // 0.5.2 丧尸 mod 的「红色警报」：城市服务不分班次全员到岗
                if (!s.ShiftOn && !alert) return true;
                const Citizen.Flags skip = Citizen.Flags.Dead | Citizen.Flags.Sick | Citizen.Flags.Arrested | Citizen.Flags.Evacuating | Citizen.Flags.MovingIn | Citizen.Flags.Student | Citizen.Flags.Tourist;
                if ((data.m_flags & skip) != 0) return true;
                if (!Shift.IsShiftBuilding(wb)) return true;
                bool free = data.m_instance == 0 && data.m_vehicle == 0;
                bool inShift, goNow;
                if (alert) { inShift = goNow = true; if (ZBridge.IsZombie(citizenID)) return true; }
                else Shift.When(citizenID, wb, out inShift, out goNow);
                bool tw = CitTrace.Watched(wb);
                string why = tw ? $"（{(alert ? "红色警报" : Shift.Name(citizenID))}，此刻 {Singleton<SimulationManager>.instance.m_currentDayTimeHour:0.0} 点，在班={inShift} 该出门={goNow} 提前量 {Shift.Lead(citizenID, wb):0.0}h，空闲={free}）" : null;
                switch (data.CurrentLocation)
                {
                    case Citizen.Location.Home:
                        if (goNow && free) { bool okm = __instance.StartMoving(citizenID, ref data, data.m_homeBuilding, wb); if (okm) Shift.Sent++; if (tw) CitTrace.Ev(citizenID, wb, "排班：在家→出门上班 " + (okm ? "成功" : "失败") + why); return false; }
                        if (!goNow) { __state = wb; data.m_workBuilding = 0; Shift.Hidden++; if (tw) CitTrace.Ev(citizenID, wb, "排班：在家·不在班，交给原版（购物娱乐）" + why); }
                        else if (tw) CitTrace.Ev(citizenID, wb, "排班：在家·该出门但身上有实体/车，交给原版" + why);
                        return true;
                    case Citizen.Location.Visit:
                        if (goNow && free && data.m_visitBuilding != 0) { bool okm = __instance.StartMoving(citizenID, ref data, data.m_visitBuilding, wb); if (okm) Shift.Sent++; if (tw) CitTrace.Ev(citizenID, wb, $"排班：在外面（{CitTrace.BName(data.m_visitBuilding)}）→出门上班 " + (okm ? "成功" : "失败") + why); return false; }
                        if (!goNow) { __state = wb; data.m_workBuilding = 0; Shift.Hidden++; if (tw) CitTrace.Ev(citizenID, wb, "排班：在外面·不在班，交给原版" + why); }
                        return true;
                    case Citizen.Location.Work:
                        if (!free) return true;
                        // 0.5.7：提前到的人（班还没开始、但在提前出门的时段里）留下等开班。原来只看 inShift，
                        // 提前到的人到岗就被送回家，到家又在「该出门」时段里再出门——来回跑，永远到不了班上（刘大妈「刚出门就下班」）
                        if (inShift || goNow) { Shift.Held++; if (tw && !inShift) CitTrace.Ev(citizenID, wb, "排班：提前到岗，留下等开班" + why); return false; }
                        { bool okm = __instance.StartMoving(citizenID, ref data, wb, data.m_homeBuilding); if (okm) Shift.Home++; if (tw) CitTrace.Ev(citizenID, wb, "排班：下班回家 " + (okm ? "成功" : "失败") + why); }
                        return false;
                }
            }
            catch (Exception e) { Stats.Error(e); }
            return true;
        }
        static void PfPrefix(ref CitizenInstance data) { try { PathFail.Note(ref data); } catch { } }
        static void IpPrefix(ref CitizenInstance citizenData) { try { PathFail.Note(ref citizenData); } catch { } }

        static void DistPostfix(TransferManager.TransferReason material, ref float __result)
        {
            if (material >= TransferManager.TransferReason.Worker0 && material <= TransferManager.TransferReason.Worker3 && __result > 0f)
                __result *= Mathf.Clamp(Settings.I.JobDistWeight, 1f, 30f);
        }

        // ---- 停工楼上班（0.4.2）----
        // 只放行「去自己的工作单位」：楼已建成、没被拆/废弃/倒塌、玩家没关（m_productionRate>0），只是因为停工丢了 Active。调用期间临时补上 Active，结束复原。
        public static int ActiveLent;
        static void MovePrefix(ref Citizen data, ushort targetBuilding, out bool __state)
        {
            __state = false;
            try
            {
                if (targetBuilding == 0 || targetBuilding != data.m_workBuilding) return;
                var bs = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
                const Building.Flags need = Building.Flags.Created | Building.Flags.Completed;
                const Building.Flags mask = need | Building.Flags.Deleted | Building.Flags.Abandoned | Building.Flags.Collapsed | Building.Flags.Active;
                if ((bs[targetBuilding].m_flags & mask) != need || bs[targetBuilding].m_productionRate == 0) return;
                bs[targetBuilding].m_flags |= Building.Flags.Active; __state = true; ActiveLent++;
            }
            catch (Exception e) { Stats.Error(e); }
        }
        static Exception MoveFinalizer(Exception __exception, ushort targetBuilding, bool __state)
        {
            if (__state) Singleton<BuildingManager>.instance.m_buildings.m_buffer[targetBuilding].m_flags &= ~Building.Flags.Active;
            if (__exception != null) Stats.Error(__exception);
            return __exception;
        }

        static void MovePostfix(uint citizenID, ref Citizen data, ushort sourceBuilding, ushort targetBuilding, bool __result, bool __state)
        {
            try
            {
                if (targetBuilding != 0 && CitTrace.Watched(targetBuilding))
                    CitTrace.Ev(citizenID, targetBuilding, $"StartMoving 从 {sourceBuilding} 去 {targetBuilding}：{(__result ? "成功出门" : "失败（原版拒绝）")}{(__state ? "，借了 Active" : "")}，此刻实体 {data.m_instance} 车 {data.m_vehicle}");
                else if (sourceBuilding != 0 && data.m_workBuilding != 0 && CitTrace.Watched(data.m_workBuilding))
                    CitTrace.Ev(citizenID, data.m_workBuilding, $"StartMoving 从 {sourceBuilding} 去别处 {targetBuilding}（{CitTrace.BName(targetBuilding)}）：{(__result ? "成功" : "失败")}");
            }
            catch { }
        }

        static MethodInfo emptyMi; [ThreadStatic] static bool inEmpty; public static int KeptStaff;
        // 只拦「因为本 mod 停工而失去 Active」的那一次清场：楼建好了、玩家没关、没倒没废没疏散、统计里是本 mod 判的停工。
        // 访客、学生、住客照原版送走，员工（Work 单元）留下。
        static bool EmptyPrefix(CommonBuildingAI __instance, ushort buildingID, ref Building data, CitizenUnit.Flags flags, bool onlyMoving)
        {
            if (inEmpty || onlyMoving || flags != CitizenUnit.Flags.Created) return true;
            try
            {
                const Building.Flags bad = Building.Flags.Active | Building.Flags.Deleted | Building.Flags.Abandoned | Building.Flags.Collapsed | Building.Flags.Evacuating | Building.Flags.Flooded;
                if ((data.m_flags & (bad | Building.Flags.Completed)) != Building.Flags.Completed || data.m_productionRate == 0) return true;
                Rec r; if (!Stats.TryGet(buildingID, out r) || r.State != 2) return true;
                inEmpty = true;
                try
                {
                    var args = new object[] { buildingID, data, CitizenUnit.Flags.Visit, false };
                    emptyMi.Invoke(__instance, args); data = (Building)args[1];
                    args = new object[] { buildingID, data, CitizenUnit.Flags.Student, false };
                    emptyMi.Invoke(__instance, args); data = (Building)args[1];
                }
                finally { inEmpty = false; }
                KeptStaff++;
                if (CitTrace.Watched(buildingID)) CitTrace.Write($"[{Singleton<SimulationManager>.instance.m_currentDayTimeHour:0.0}点] {CitTrace.BName(buildingID)}｜停工楼原版要清场：员工留下（访客/学生照常送走）");
                return false;
            }
            catch (Exception e) { Stats.Error(e); return true; }
        }

        static Exception LocFinalizer(Exception __exception, ref Citizen data, ushort __state)
        {
            if (__state != 0 && data.m_workBuilding == 0) data.m_workBuilding = __state;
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
            privFactor = Mathf.Min(1f, Core.Curve(Core.Evaluate(buildingID, ref buildingData, info, cat, wp, -1)) / 100f);
            privActive = privFactor < 1f;
        }
        static Exception PrivateFinalizer(Exception __exception, ushort buildingID, ref Building buildingData)
        {
            bool was = privActive; privActive = false;
            // 0.5.9（用户 2026-12-20「第一银行 0 人在岗为啥显示正常运营」）：商业/工业/办公的原版逐步模拟在末尾重算 m_problems，
            // 把 prefix 里加的「缺工人」图标冲掉了，产能其实已经降了但看不出来。原版跑完再补一次图标。
            try
            {
                Rec r;
                if (was && Settings.I.ShowIcon && Stats.TryGet(buildingID, out r) && r.State == 2)
                    buildingData.m_problems = Notification.AddProblems(buildingData.m_problems, new Notification.ProblemStruct(Notification.Problem1.NoWorkers));
            }
            catch { }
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
        public string Name; public int Cat, Wp, Hired, Present, Commuting; public float Eff, Att, AttS, Rel, Budget; public byte State; public float CommuteSec; public int CommuteN; public uint Frame;
        public float Credit, PerArrival, Rate; public int Arrivals;   // 0.6.0 来一人续一段：剩余营业小时、每人续几小时、累计进楼人次
        public float AvgPresent;   // 0.5.11 最近 N 游戏小时的平均在岗人数（指数平均，按真实经过的帧数加权）
        public int Wp0, Wp1, Wp2, Wp3, Ed0, Ed1, Ed2, Ed3;
    }

    // 一次通勤：按方式分段计帧（每次评估这栋楼时采样一次，精度约 256 帧）
    public class Trip { public uint Start, LastSample; public byte Cur; public uint[] T = new uint[6]; public int Kinds; public uint LastFlags; public int LastPct = -1; }
    public class Commute { public float Sec; public uint[] T = new uint[6]; public int Kinds; public float Km; public uint Frame; public ushort Work; }
    public static class Modes
    {
        public const byte Walk = 0, Wait = 1, Transit = 2, Car = 3, Bike = 4, Taxi = 5;
        public static readonly string[] Name = { "步行", "等车", "公共交通", "开车", "自行车", "出租车" };
        public static readonly string[] Kind = { "公交车", "地铁", "火车", "有轨电车", "无轨电车", "渡轮", "单轨", "缆车", "飞艇/直升机/飞机" };
        public static float Minutes(uint frames) { try { return frames * SimulationManager.DAYTIME_FRAME_TO_HOUR * 60f / DaySlow.K; } catch { return frames / 60f; } }   // 0.5.12：一天变慢后同样的帧数是更短的游戏时间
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
            if (c.Km > 0f && c.Km < 0.3f) return $"只有 {c.Km:0.0} 公里却花了 {Dur((uint)(c.Sec * 60))}：时间耗在出门、绕路或等红绿灯，换交通方式没用，看看楼门口的路是不是绕";
            if (mm == Walk) return c.Km <= s.BikeKm ? $"走路太慢，{c.Km:0.0} 公里内：修自行车道、让他骑车" : $"走路太慢，{c.Km:0.0} 公里：在家和单位附近加公交";
            if (mm == Bike) return c.Km <= s.BikeKm ? $"骑车 {c.Km:0.0} 公里也要 {Dur((uint)(c.Sec * 60))}：路线绕，修直达的自行车道" : $"骑车也慢（{c.Km:0.0} 公里）：太远了，加公交";
            if (mm == Car || mm == Taxi) return c.Km > 0f && c.Sec / c.Km < s.CarJamSecPerKm ? "车速正常，时间花在走到车、找车位上（不是堵车）" : "开车也慢：路上堵，考虑公交/地铁分流";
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
        // 「来上班·开车」「下班中·公交车」这种：路上的人带上此刻的交通工具；来上班的再带上进度 %
        public static string Text(uint c, Citizen[] cits, CitizenInstance[] insts)
        {
            int st = Of(c, cits, insts);
            if (st != 1 && st != 2 && st != 5) return Name[st];
            int kind; byte m = Modes.Detect(c, cits, insts, out kind);
            string how = m == Modes.Transit ? Modes.KindNames(kind) : Modes.Name[m];
            int pct = st == 1 ? Progress(c, cits, insts) : -1;
            string ph = st == 1 ? Phase(c, cits, insts) : null;
            return Name[st] + "·" + how + (ph != null ? " " + ph : pct >= 0 ? $" {pct}%" : "");
        }
        // 0.5.5（用户 2026-12-20「一直 0%」）：0% 有好几种原因，分开写清楚；返回 null = 正常在路上，用百分比
        public static string Phase(uint c, Citizen[] cits, CitizenInstance[] insts)
        {
            ushort i = cits[c].m_instance; if (i == 0) return cits[c].m_vehicle != 0 ? null : "还没出门";
            var f = insts[i].m_flags;
            if ((f & CitizenInstance.Flags.WaitingPath) != 0) return "在等寻路";
            if ((f & CitizenInstance.Flags.WaitingTransport) != 0) return "在等公交";
            if ((f & CitizenInstance.Flags.WaitingTaxi) != 0) return "在等出租车";
            if ((f & (CitizenInstance.Flags.TryingSpawnVehicle | CitizenInstance.Flags.EnteringVehicle)) != 0) return "正在取车/上车";
            if ((f & CitizenInstance.Flags.InsideBuilding) != 0 && cits[c].m_vehicle == 0) return "还在楼里没出来";
            int p = Progress(c, cits, insts); if (p < 0) return "位置未知";
            if (p == 0)
            {
                float left, total; Dist(c, cits, insts, out left, out total);
                if (left > total * 1.02f) return $"绕路中（离单位 {left / 1000f:0.0} km，比出发时还远）";
            }
            return null;
        }
        static void Dist(uint c, Citizen[] cits, CitizenInstance[] insts, out float left, out float total)
        {
            left = total = 0f;
            ushort wb = cits[c].m_workBuilding, i = cits[c].m_instance; if (wb == 0 || i == 0) return;
            var bs = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            ushort src = insts[i].m_sourceBuilding; if (src == 0 || src == wb) src = cits[c].m_homeBuilding; if (src == 0) return;
            ushort v = cits[c].m_vehicle;
            Vector3 pos = v != 0 ? Singleton<VehicleManager>.instance.m_vehicles.m_buffer[v].GetLastFramePosition() : insts[i].GetLastFramePosition();
            Vector3 w = bs[wb].m_position, s = bs[src].m_position;
            total = new Vector2(w.x - s.x, w.z - s.z).magnitude; left = new Vector2(w.x - pos.x, w.z - pos.z).magnitude;
        }
        // 0.5.1 通勤进度（用户 2026-12-20：只看累计时间看不出走到哪了）：按直线距离算，1 −（此刻到单位）÷（出发楼到单位）。
        // 坐车/骑车时人的实体位置不更新，改用所在车辆的位置。绕路时会先低后高，只是参考；-1 = 算不出来。
        public static int Progress(uint c, Citizen[] cits, CitizenInstance[] insts)
        {
            ushort wb = cits[c].m_workBuilding, i = cits[c].m_instance; if (wb == 0 || i == 0) return -1;
            var bs = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            ushort src = insts[i].m_sourceBuilding; if (src == 0 || src == wb) src = cits[c].m_homeBuilding; if (src == 0) return -1;
            Vector3 pos; ushort v = cits[c].m_vehicle;
            if (v != 0) pos = Singleton<VehicleManager>.instance.m_vehicles.m_buffer[v].GetLastFramePosition();
            else pos = insts[i].GetLastFramePosition();
            Vector3 w = bs[wb].m_position, s = bs[src].m_position;
            float total = new Vector2(w.x - s.x, w.z - s.z).magnitude; if (total < 1f) return -1;
            float left = new Vector2(w.x - pos.x, w.z - pos.z).magnitude;
            return Mathf.Clamp(Mathf.RoundToInt(100f * (1f - left / total)), 0, 100);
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
        // 0.6.0：市民此刻在哪栋楼上班（上次看到在岗的楼）。不在岗就移除；再次看到在岗 = 一次进楼
        static readonly Dictionary<uint, ushort> atWork = new Dictionary<uint, ushort>();
        public static int Group(int cat) { var s = Settings.I; return cat == Cats.Commercial ? 0 : cat == Cats.Industrial ? 1 : cat == Cats.Office ? 2 : s.ShiftOn && Shift.IsShiftCat(cat) ? 3 : 4; }
        public static readonly string[] GroupName = { "商业", "工业", "办公", "城市服务", "城市服务等" };   // 0.6.5：排班已取消，第 3 组不会再出现
        public static float Avg(int cat) => Mathf.Clamp(Settings.I.CreditTargetPct, 1f, 100f);   // 0.6.3：所有建筑同一个「平均」；Group 只用于日志分组
        public static float Target(int wp, int cat) => Mathf.Max(0.1f, wp * Avg(cat) / 100f);   // 一天要来几人次
        public static float PerArrival(int wp, int cat) => 24f / Target(wp, cat);
        public static bool CreditOn(int cat) { var s = Settings.I; return s.PrivCredit && s.Mode == 1 && (Cats.IsPrivate(cat) || s.CreditServices); }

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

        // 0.5.6（用户 2026-12-20「他怎么刚出门就下班了」）：上班半路没到就不去了，记下来、抽样写日志
        static uint nextBrokenLog;
        static void Broken(uint c, ushort work, Trip tr, uint frame, string how)
        {
            CommuteBreak.Note(work);
            if (frame < nextBrokenLog) return; nextBrokenLog = frame + 1024;
            var bm = Singleton<BuildingManager>.instance; var cm = Singleton<CitizenManager>.instance;
            Debug.Log($"[StaffRequired] 上班中断：{cm.GetCitizenName(c)} 去「{bm.GetBuildingName(work, InstanceID.Empty)}」走了 {Modes.Dur(frame - tr.Start)} 后{how}（最后进度 {(tr.LastPct >= 0 ? tr.LastPct + "%" : "未知")}，最后实体标志 0x{tr.LastFlags:X}，此刻位置 {cm.m_citizens.m_buffer[c].CurrentLocation}；累计 {CommuteBreak.Total}）");
        }

        // 返回产出系数 0..1（1 = 不干预）；顺便更新统计、通勤、图标
        public static float Evaluate(ushort id, ref Building b, BuildingInfo info, int cat, int wp, int aliveHiredFromGame)
        {
            var s = Settings.I;
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            var cm = Singleton<CitizenManager>.instance; var units = cm.m_units.m_buffer; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer;
            int hired = 0, present = 0, commuting = 0, e0 = 0, e1 = 0, e2 = 0, e3 = 0, arrived = 0;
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
                        if (c == 0 || cits[c].Dead || cits[c].m_workBuilding != id || ZBridge.IsZombie(c)) continue;
                        hired++;
                        switch (cits[c].EducationLevel) { case Citizen.Education.Uneducated: e0++; break; case Citizen.Education.OneSchool: e1++; break; case Citizen.Education.TwoSchools: e2++; break; default: e3++; break; }
                        var loc = cits[c].CurrentLocation;
                        Trip tr;
                        lock (Trips) Trips.TryGetValue(c, out tr);
                        if (loc == Citizen.Location.Work)
                        {
                            present++;
                            lock (atWork) { ushort was; if (!atWork.TryGetValue(c, out was) || was != id) { atWork[c] = id; arrived++; } }
                            if (tr != null)
                            {
                                tr.T[tr.Cur] += frame - tr.LastSample;
                                float sec = (frame - tr.Start) / 60f;
                                if (sec > 0) CommuteQuit.OnTrip(c, frame - tr.Start, false);   // 0.7.0：超过 3600 的也算（原来被丢掉的正是最慢的那批）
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
                            lock (atWork) atWork.Remove(c);
                            ushort ii = cits[c].m_instance;
                            bool toWork = (ii != 0 && insts[ii].m_targetBuilding == id) || (cits[c].m_vehicle != 0 && tr != null);
                            if (toWork)
                            {
                                commuting++;
                                int kind; byte mode = Modes.Detect(c, cits, insts, out kind);
                                if (tr == null) { tr = new Trip { Start = frame, LastSample = frame, Cur = mode }; lock (Trips) Trips[c] = tr; }
                                else { tr.T[tr.Cur] += frame - tr.LastSample; tr.LastSample = frame; tr.Cur = mode; }
                                tr.Kinds |= kind;
                                if (ii != 0) tr.LastFlags = (uint)insts[ii].m_flags;
                                tr.LastPct = WorkState.Progress(c, cits, insts);
                            }
                            else if (tr != null) { Broken(c, id, tr, frame, "改去了别处"); CommuteQuit.OnTrip(c, frame - tr.Start, true); lock (Trips) Trips.Remove(c); }
                        }
                        else
                        {
                            lock (atWork) atWork.Remove(c);
                            if (tr != null) { Broken(c, id, tr, frame, loc == Citizen.Location.Home ? "回了家" : "去了别的楼"); CommuteQuit.OnTrip(c, frame - tr.Start, true); lock (Trips) Trips.Remove(c); }
                        }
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
            if (s.Mode == 2 && global && frame >= nextGlobalWarn) { nextGlobalWarn = frame + 8192; Debug.Log($"[StaffRequired] 警告：全城平均到岗率只有 {CityAtt * 100:0}%（低于 {s.MinCityAtt:0}%），像是作息、夜间或步速等全局原因，暂不按到岗扣分；在编不足仍照扣"); }
            float rel = CityAtt <= 0f || global ? 1f : Mathf.Min(1f, attS / Mathf.Max(CityAtt * s.AttTolerance / 100f, 0.01f));
            float cAvg = cN > 0 ? cSum / cN : 0f;
            if (s.RequireLongCommute && rel < 1f && (CityCommute <= 0f || commuteSamples < 30 || cN == 0 || cAvg < CityCommute)) rel = 1f;   // 通勤不比全城长：不是交通问题，不扣
            float eff;
            bool svc = !Cats.IsPrivate(cat);
            bool shiftCat = svc && s.ShiftOn && Shift.IsShiftCat(cat);
            // 0.5.11（用户 2026-12-20：「亲眼看见小人进去大楼才动」+ 人走了不要马上停）：
            //   有人进楼 → 立刻按此刻人数算（马上开工）；人走了 → 按最近 N 游戏小时平均在岗人数慢慢降，降到停工线以下才停
            float dtH = prev.Frame == 0 ? 0f : (frame - prev.Frame) / Shift.FramesPerHour;
            float aw = Mathf.Clamp01(dtH / Mathf.Max(0.5f, s.WindowHours));
            float avgP = prev.Frame == 0 ? present : prev.AvgPresent * (1f - aw) + present * aw;
            bool useAvg = s.WindowHours > 0.01f && (!svc || s.WindowServices);
            float people = useAvg ? Mathf.Max(present, avgP) : present;
            // 0.6.0 来一人续一段（只管商业/工业/办公、到岗·绝对口径）：余量按游戏小时往下走，每进楼一人 + PerArrival(wp)
            bool credit = CreditOn(cat);
            float per = PerArrival(wp, cat);
            float cr = prev.Frame == 0 ? s.PrivCreditStart : Mathf.Max(0f, prev.Credit - dtH);
            cr = Mathf.Min(Mathf.Max(s.PrivCreditCap, per), cr + arrived * per);
            // 最近 24 小时进楼人次（指数衰减计数）；读档后从「刚好达标」开始，不会一上来就判人多或人少
            float rate = prev.Frame == 0 ? Target(wp, cat) : prev.Rate * Mathf.Exp(-dtH / 24f) + arrived;
            switch (s.Mode)
            {
                case 0: eff = staffing; break;
                // 0.4.0 到岗·绝对：排班的城市服务按「本班岗位」算（一班约占全部岗位 1/班次数），其余按全部岗位
                case 1: eff = Mathf.Clamp(people / Mathf.Max(1f, shiftCat ? wp / (float)Mathf.Clamp(s.Shifts, 2, 3) : wp), 0f, 3f); break;
                default: eff = staffing * rel; break;
            }
            bool on = cat >= 0 && cat < s.CatOn.Length && s.CatOn[cat];
            float stop = (svc ? s.SvcStop : s.StopBelowPercent) / 100f, full = Mathf.Max((svc ? s.SvcFull : s.FullAtPercent) / 100f, stop + 0.01f);
            // 等效预算：到岗率 = 满效线 ↔ 预算 100%；人多（只限城市服务）像调高预算，最高 MaxBudget；低于停工线 = 0
            float budget = 100f; byte state = 0;
            if (on)
            {
                float cap = svc && s.Bonus ? Mathf.Clamp(s.MaxBudget, 100f, 150f) : 100f;
                if (credit)
                {
                    if (cr <= 0f) { budget = 0f; state = 2; }   // 只看余量：进楼那一刻已续上；待得久不额外加时间，大小楼一个标准
                    // 营业就是原版效率：不因人多加成、不因人少降效（用户 2026-12-21「不要因为人多或人少影响它原本的效率」）
                }
                else if (eff < stop) { budget = 0f; state = 2; }
                else { budget = Mathf.Clamp(100f * eff / full, 0f, cap); if (budget < 100f) state = 1; }
            }
            // 图标「工人不足」(NoWorkers)。
            // 0.6.6（用户 2026-12-22 截图：垃圾焚化炉在编 30/30、余量 11.6 小时、状态正常，仍挂着「工人不足」）：
            //   原版只有 PrivateBuildingAI.HandleWorkers 会加/撤这个图标（全程序集扫 IL 核过：常量 0x400000 / 0x4000000000400000 只在那里出现），
            //   城市服务等 PlayerBuildingAI 原版从不碰它。原来只撤「本次运行里自己加的」（ourIcon 是内存数组），
            //   读档后 ourIcon 清零，存档里带着的旧图标就再也没人撤 —— 永远挂着。
            //   改法：原版不管的建筑由本 mod 全权负责，不停工就撤；原版会管的（商业/工业/办公）仍只撤自己加的。
            var noWorkers = new Notification.ProblemStruct(Notification.Problem1.NoWorkers);
            if (id < ourIcon.Length)
            {
                bool vanillaOwns = info.m_buildingAI is PrivateBuildingAI;
                if (state == 2 && s.ShowIcon) { b.m_problems = Notification.AddProblems(b.m_problems, noWorkers); ourIcon[id] = true; }
                else if (ourIcon[id] || !vanillaOwns) { if ((b.m_problems & noWorkers).IsNotNone) b.m_problems = Notification.RemoveProblems(b.m_problems, noWorkers); ourIcon[id] = false; }
            }
            int l0, l1, l2, l3; Levels(id, ref b, info, out l0, out l1, out l2, out l3);
            Stats.Put(id, new Rec { Name = prev.Name ?? Singleton<BuildingManager>.instance.GetBuildingName(id, InstanceID.Empty) ?? info.name, Cat = cat, Wp = wp, Hired = hired, Present = present, Commuting = commuting,
                Eff = eff, Att = att, AttS = attS, Rel = rel, State = on ? state : (byte)3, Budget = on ? budget : 100f, CommuteSec = cN > 0 ? cSum / cN : 0f, CommuteN = cN, Frame = frame, AvgPresent = avgP, Credit = cr, PerArrival = per, Rate = rate, Arrivals = prev.Arrivals + arrived,
                Wp0 = l0, Wp1 = l1, Wp2 = l2, Wp3 = l3, Ed0 = e0, Ed1 = e1, Ed2 = e2, Ed3 = e3 });
            return on ? budget : 100f;
        }

        // 原版预算曲线（PlayerBuildingAI.GetProductionRate，2026-12-19 反汇编核过）：预算 % → 产出 %
        //   <100：b²/100（50% → 25%）；100–150：b − (100−b)²/100（150% → 125%）；>150：125
        public static float Curve(float b)
        {
            if (b < 100f) return b * b / 100f;
            if (b > 150f) return 125f;
            return b - (100f - b) * (100f - b) / 100f;
        }

        public static void ResetCommute() { CityCommute = -1f; commuteSamples = 0; }
        public static void ClearIcons() { Array.Clear(ourIcon, 0, ourIcon.Length); lock (Trips) Trips.Clear(); lock (Lasts) Lasts.Clear(); lock (atWork) atWork.Clear(); }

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
                        if (c != 0 && !cits[c].Dead && cits[c].m_workBuilding == id && !ZBridge.IsZombie(c)) l.Add(c);
                u = units[u].m_nextUnit;
            }
            return l;
        }
    }

    public static class CommuteBreak
    {
        static readonly Dictionary<ushort, KeyValuePair<int, uint>> map = new Dictionary<ushort, KeyValuePair<int, uint>>();
        public static int Total;
        public static void Note(ushort b)
        {
            uint f = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            lock (map) { KeyValuePair<int, uint> e; map.TryGetValue(b, out e); map[b] = new KeyValuePair<int, uint>(e.Key + 1, f); }
            Total++;
        }
        public static int Recent(ushort b)
        {
            KeyValuePair<int, uint> e; lock (map) if (!map.TryGetValue(b, out e)) return 0;
            return Singleton<SimulationManager>.instance.m_currentFrameIndex - e.Value < (uint)(Shift.FramesPerHour * 3f) ? e.Key : 0;
        }
        public static void Reset() { lock (map) map.Clear(); Total = 0; }
    }

    // ---------------- 逐人追踪（0.5.7，用户 2026-12-20「多写一些日志，别折腾我」） ----------------
    // 被追踪的楼：面板当前选中的楼 + 实验文件里点名的楼。这些楼的每个员工：排班决定、StartMoving 结果、寻路失败、
    // 以及每 64 帧一次的状态快照（变了才写）。写到 %LOCALAPPDATA%\Colossal Order\Cities_Skylines\StaffTrace\trace_*.log，不进 output_log。
    public static class CitTrace
    {
        public static volatile ushort Selected;
        public static readonly HashSet<ushort> Extra = new HashSet<ushort>();
        static readonly Dictionary<uint, string> last = new Dictionary<uint, string>();
        static StreamWriter w; static string path; static int lines; static readonly object L = new object();
        public static string FilePath => path;

        public static bool Watched(ushort b)
        {
            if (b == 0 || !Settings.I.TraceOn) return false;
            if (b == Selected) return true;
            lock (Extra) return Extra.Count > 0 && Extra.Contains(b);
        }
        public static string BName(ushort b)
        {
            if (b == 0) return "无";
            try { return Singleton<BuildingManager>.instance.GetBuildingName(b, InstanceID.Empty) ?? ("楼" + b); } catch { return "楼" + b; }
        }
        static string Clock()
        {
            var sm = Singleton<SimulationManager>.instance;
            float h = sm.m_currentDayTimeHour; return $"{(int)h:00}:{(int)((h % 1f) * 60):00} 帧{sm.m_currentFrameIndex}";
        }
        public static void Write(string s)
        {
            lock (L)
            {
                try
                {
                    if (w == null)
                    {
                        var dir = Path.Combine(DataLocation.localApplicationData, "StaffTrace"); Directory.CreateDirectory(dir);
                        path = Path.Combine(dir, "trace_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
                        w = new StreamWriter(path, true, new System.Text.UTF8Encoding(true)) { AutoFlush = true };
                        Debug.Log("[StaffRequired] 逐人追踪日志：" + path);
                    }
                    if (lines++ > 300000) return;
                    w.WriteLine(s);
                }
                catch { }
            }
        }
        public static void Ev(uint c, ushort b, string what)
        {
            string nm = "市民"; try { nm = Singleton<CitizenManager>.instance.GetCitizenName(c) ?? nm; } catch { }
            Write($"[{Clock()}] {BName(b)}｜{nm}#{c}｜{what}");
        }
        public static void Close() { lock (L) { try { w?.Close(); } catch { } w = null; lines = 0; } lock (last) last.Clear(); }

        // 状态快照：变了才写
        public static void Tick()
        {
            var sm = Singleton<SimulationManager>.instance; if ((sm.m_currentFrameIndex & 63) != 0 || !Settings.I.TraceOn) return;
            var list = new List<ushort>(); if (Selected != 0) list.Add(Selected); lock (Extra) foreach (var b in Extra) if (!list.Contains(b)) list.Add(b);
            if (list.Count == 0) return;
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var insts = cm.m_instances.m_buffer;
            foreach (var b in list)
                foreach (var c in Core.Workers(b))
                {
                    ushort i = cits[c].m_instance; var loc = cits[c].CurrentLocation;
                    string inst = i == 0 ? "无实体" : $"实体{i} 标志0x{(uint)insts[i].m_flags:X} 从{insts[i].m_sourceBuilding} 到{insts[i].m_targetBuilding}（{BName(insts[i].m_targetBuilding)}）";
                    string st = $"{WorkState.Text(c, cits, insts)}｜位置={loc} 所在={BName(cits[c].GetBuildingByLocation())}｜{inst}｜车{cits[c].m_vehicle}｜家{cits[c].m_homeBuilding} 外出{cits[c].m_visitBuilding}｜标志0x{(uint)cits[c].m_flags:X}";
                    string prev; bool changed; lock (last) { changed = !last.TryGetValue(c, out prev) || prev != st; if (changed) last[c] = st; }
                    if (changed) Ev(c, b, "状态 " + st);
                }
        }
    }

    // ---------------- 自动实验（0.5.7）：%LOCALAPPDATA%\Colossal Order\Cities_Skylines\KiroExperiment.txt ----------------
    // 由 scripts\run_experiment.py 写入：读档后自动取消暂停、设速度、追踪点名的楼，跑满 N 分钟（真实时间）后写总结并退出游戏。
    // 读完就把文件改名成 .done，平时正常开游戏不会触发。
    public static class Experiment
    {
        public static bool On; static float endAt, nextPulse; static int speed = 3; static bool quit = true; static string[] names = new string[0];
        public static readonly Dictionary<string, string> Kv = new Dictionary<string, string>();
        static string FileP => Path.Combine(DataLocation.localApplicationData, "KiroExperiment.txt");
        public static void Start()
        {
            On = false; Kv.Clear();
            try
            {
                if (!File.Exists(FileP)) return;
                foreach (var ln in File.ReadAllLines(FileP)) { int k = ln.IndexOf('='); if (k > 0) Kv[ln.Substring(0, k).Trim()] = ln.Substring(k + 1).Trim(); }
                // 0.5.10：不再改名成 .done（其他 mod 读不到，又去读 .done，结果泄漏到玩家自己开的下一局）；文件由实验脚本收尾时删除，另带过期时间
                string ex; long exp; if (!Kv.TryGetValue("expires", out ex) || !long.TryParse(ex, out exp) || DateTime.UtcNow.Ticks > exp) { Debug.Log("[Experiment] 实验文件已过期，忽略"); Kv.Clear(); return; }
                float min = 8f; string v;
                if (Kv.TryGetValue("minutes", out v)) float.TryParse(v, out min);
                if (Kv.TryGetValue("speed", out v)) int.TryParse(v, out speed);
                if (Kv.TryGetValue("quit", out v)) quit = v != "0";
                names = Kv.TryGetValue("buildings", out v) ? v.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries) : new string[0];
                On = true; endAt = Time.realtimeSinceStartup + min * 60f; nextPulse = 0f;
                Debug.Log($"[Experiment] 开始：{min} 分钟，速度 {speed}，追踪 {string.Join("、", names)}，结束后{(quit ? "退出游戏" : "不退出")}");
                Singleton<SimulationManager>.instance.AddAction(() => MatchBuildings());
            }
            catch (Exception e) { Debug.LogWarning("[Experiment] 读实验文件失败: " + e.Message); }
        }
        static void MatchBuildings()
        {
            var bm = Singleton<BuildingManager>.instance; var bs = bm.m_buildings.m_buffer; int n = 0;
            for (ushort b = 1; b < bs.Length; b++)
            {
                if ((bs[b].m_flags & Building.Flags.Created) == 0 || bs[b].m_parentBuilding != 0) continue;
                string nm = null; try { nm = bm.GetBuildingName(b, InstanceID.Empty); } catch { }
                if (string.IsNullOrEmpty(nm)) continue;
                foreach (var k in names) if (nm.Contains(k.Trim())) { lock (CitTrace.Extra) CitTrace.Extra.Add(b); n++; CitTrace.Write($"[实验] 追踪 {nm} #{b}"); break; }
            }
            Debug.Log($"[Experiment] 追踪的楼 {n} 栋");
        }
        public static void Update()
        {
            if (!On) return;
            float t = Time.realtimeSinceStartup;
            if (t >= nextPulse)
            {
                nextPulse = t + 30f;
                var sm = Singleton<SimulationManager>.instance; sm.SimulationPaused = false; sm.SelectedSimulationSpeed = Mathf.Clamp(speed, 1, 3);
                Debug.Log("[Experiment] 心跳：" + Stats.Summary(false));
            }
            if (t >= endAt)
            {
                On = false;
                Debug.Log("[Experiment] 结束：" + Stats.Summary(true));
                CitTrace.Write("[实验] 结束");
                if (quit) { CitTrace.Close(); Application.Quit(); }
            }
        }
    }

    // ---------------- 上班寻路失败（0.5.3） ----------------
    // HumanAI.PathfindFailure(ushort, ref CitizenInstance)（虚方法，ResidentAI 没重写）和 CitizenAI.InvalidPath（非虚），2026-12-20 反射核过
    public static class PathFail
    {
        struct E { public int N; public uint Last; }
        static readonly Dictionary<ushort, E> map = new Dictionary<ushort, E>();
        public static int Total;
        public static void Note(ref CitizenInstance ci)
        {
            uint c = ci.m_citizen; ushort t = ci.m_targetBuilding; if (c == 0 || t == 0) return;
            if (Singleton<CitizenManager>.instance.m_citizens.m_buffer[c].m_workBuilding != t) return;   // 只记「去上班」
            uint f = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            lock (map) { E e; map.TryGetValue(t, out e); e.N++; e.Last = f; map[t] = e; }
            Total++;
            if (CitTrace.Watched(t)) CitTrace.Ev(c, t, $"寻路失败（去上班找不到路），实体标志 0x{(uint)ci.m_flags:X}，出发楼 {ci.m_sourceBuilding}（{CitTrace.BName(ci.m_sourceBuilding)}）");
        }
        // 最近 3 游戏小时内有失败才算
        public static bool Get(ushort b, out int n, out uint last)
        {
            E e; bool ok; lock (map) ok = map.TryGetValue(b, out e); n = e.N; last = e.Last;
            return ok && Singleton<SimulationManager>.instance.m_currentFrameIndex - e.Last < (uint)(Shift.FramesPerHour * 3f);
        }
        public static void Reset() { lock (map) map.Clear(); Total = 0; }
    }

    // ---------------- 一天变慢（0.5.12，用户 2026-12-20「游戏时间流逝比较快，调慢一些时间流速」） ----------------
    // 原版（SimulationManager.SimulationStep 反汇编核过）：每帧先调 OnBeforeSimulationFrame，再 帧号+1、日期 += m_timePerFrame，
    //   然后 钟点帧 = (帧号 + m_dayTimeOffsetFrames) & 65535。所以在 OnBefore 里按 (k-1)/k 的几率「这一帧钟不走」：
    //   偏移 -1 抵掉帧号 +1，日期先减一帧的时长抵掉随后的加。钟点和日历一起慢 k 倍；车、人、经济照旧按帧跑。
    // 效果：同样走 1 公里，花的游戏小时变成 1/k；夜晚、白天都更长。
    public static class DaySlow
    {
        static float acc;
        public static float K => Mathf.Clamp(Settings.I.DaySlow, 1f, 8f);
        public static void Tick()
        {
            float k = K; if (k <= 1.001f) return;
            var sm = Singleton<SimulationManager>.instance;
            if (!sm.m_enableDayNight) return;
            acc += 1f / k;
            if (acc >= 1f) { acc -= 1f; return; }   // 这一帧钟照常走
            sm.m_dayTimeOffsetFrames = sm.m_dayTimeOffsetFrames - 1u;
            var md = sm.m_metaData; if (md != null) md.m_currentDateTime = md.m_currentDateTime - sm.m_timePerFrame;
        }
    }

    // ---------------- 和丧尸 mod 联动（0.5.2，按名字反射，丧尸 mod 没装就全部返回 false） ----------------
    public static class ZBridge
    {
        static FieldInfo fAlert; static Func<uint, bool> isZombie; static uint nextTry; static bool found;
        static void Find()
        {
            uint f = Singleton<SimulationManager>.exists ? Singleton<SimulationManager>.instance.m_currentFrameIndex : 0u;
            if (found || f < nextTry) return;
            nextTry = f + 4096;
            try
            {
                Type t = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())   // 热重载会有多份，取最后加载的
                    if (a.GetName().Name == "ZombieOutbreak") { var x = a.GetType("ZombieOutbreak.Z"); if (x != null) t = x; }
                if (t == null) return;
                fAlert = t.GetField("RedAlert", BindingFlags.Static | BindingFlags.Public);
                var m = t.GetMethod("IsZombie", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(uint) }, null);
                if (m != null) isZombie = (Func<uint, bool>)Delegate.CreateDelegate(typeof(Func<uint, bool>), m);
                found = fAlert != null || isZombie != null;
                if (found) Debug.Log($"[StaffRequired] 已连上丧尸 mod：红色警报 {(fAlert != null ? "可读" : "没有")}，丧尸判定 {(isZombie != null ? "可用" : "没有")}");
            }
            catch (Exception e) { Debug.LogWarning("[StaffRequired] 连接丧尸 mod 失败: " + e.Message); }
        }
        public static bool RedAlert { get { Find(); try { return fAlert != null && (bool)fAlert.GetValue(null); } catch { return false; } } }
        public static bool IsZombie(uint c) { Find(); try { return isZombie != null && isZombie(c); } catch { return false; } }
        public static void Reset() { found = false; nextTry = 0; fAlert = null; isZombie = null; }
    }

    // ---------------- 城市服务排班（0.4.0） ----------------
    public static class Shift
    {
        public static int Sent, Home, Held, Hidden;
        public const float BaseFramesPerHour = 65536f / 24f;   // SimulationManager.DAYTIME_FRAMES = 65536（.cctor 核过）
        public static float FramesPerHour => BaseFramesPerHour * DaySlow.K;   // 0.5.12：一天变慢后，一个游戏小时的帧数按倍数放大
        public static bool IsShiftCat(int cat) => cat >= 0 && cat <= 12;   // 电力…交通；产业区(13)、公园等(14)、商业工业办公不排班
        public static bool IsShiftBuilding(ushort id)
        {
            var b = Singleton<BuildingManager>.instance.m_buildings.m_buffer[id];
            if ((b.m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created) return false;
            var info = b.Info; if (info == null || !(info.m_buildingAI is PlayerBuildingAI)) return false;
            return IsShiftCat(Cats.Of(info.m_buildingAI.GetType()));
        }
        public static int Count => Mathf.Clamp(Settings.I.Shifts, 2, 3);
        public static int Of(uint citizenID) => (int)(citizenID % (uint)Count);
        public static float Len => 24f / Count;
        // 他这一班离开始过了几小时（0..24）
        public static float Since(uint citizenID)
        {
            float h = Singleton<SimulationManager>.instance.m_currentDayTimeHour;
            float start = Settings.I.ShiftStart + Of(citizenID) * Len;
            float d = (h - start) % 24f; if (d < 0) d += 24f; return d;
        }
        public static float Lead(uint citizenID, ushort wb)
        {
            var s = Settings.I; float lead = s.LeadDefault;
            Commute cm; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(citizenID, out cm);
            if (has && cm.Work == wb && cm.Sec > 0) lead = cm.Sec * 60f / FramesPerHour + 0.5f;
            return Mathf.Clamp(lead, 0.5f, Mathf.Min(s.LeadMax, 24f - Len - 1f));   // 留出至少 1 小时下班时间，免得刚到家又出门
        }
        // inShift = 此刻在他的班上；goNow = 该出门了（快开班了，或班上还剩 1 小时以上）
        public static void When(uint citizenID, ushort wb, out bool inShift, out bool goNow)
        {
            float since = Since(citizenID), len = Len;
            inShift = since < len;
            goNow = since < len - 1f || since >= 24f - Lead(citizenID, wb);
        }
        public static string Name(uint citizenID)
        {
            float st = (Settings.I.ShiftStart + Of(citizenID) * Len) % 24f, en = (st + Len) % 24f;
            return $"{st:00}–{en:00} 点班";
        }
    }

    // ---------------- 没车的线路：候车的人放弃 ----------------
    public class Threading : ThreadingExtensionBase
    {
        public override void OnUpdate(float realTimeDelta, float simulationTimeDelta)
        {
            bool mod = (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
            if (mod && Input.GetKeyDown(KeyCode.C)) TablePanel.Toggle();
            try { Experiment.Update(); } catch (Exception e) { Debug.LogWarning("[Experiment] " + e.Message); }
        }
        public override void OnBeforeSimulationFrame()
        {
            try { DaySlow.Tick(); } catch (Exception e) { Stats.Error(e); }
        }
        public override void OnAfterSimulationFrame()
        {
            try { Transit.Tick(); } catch (Exception e) { Stats.Error(e); }
            try { JobHop.Tick(); } catch (Exception e) { Stats.Error(e); }
            try { CommuteQuit.Tick(); } catch (Exception e) { Stats.Error(e); }
            try { CitTrace.Tick(); } catch (Exception e) { Stats.Error(e); }
        }
    }

    // ---------------- 通勤太远就辞职/搬家（0.7.0） ----------------
    // 每完成一次去上班的通勤记一次（半路放弃的按设置也算），一个游戏日只按当天第一次算；当天有一次不远就清零。
    // 连续 N 天太远 → 按几率进入名单：阶段 1 待辞职 → 2 找工作中 → 3 待搬走。动作只在他在家、没实体、不在车上时做（同就近换工作）。
    // 辞职 Citizen.SetWorkplace(c,0,0)；换住处 ResidentAI.TryMoveFamily / TryMoveAwayFromHome；离城 CitizenManager.ReleaseCitizen（原版居民离城就是这样，反编译核过）。
    // 不存档：读档后天数从零数，正在找工作的人就是普通的待业者。
    public static class CommuteQuit
    {
        class St { public int Streak, LastDay = int.MinValue, StageDay, Quits, CoolUntil = int.MinValue; public byte Stage; public float LastH; public bool Tried; public ushort HomeAtTry; }
        static readonly Dictionary<uint, St> map = new Dictionary<uint, St>();
        static readonly List<uint> keys = new List<uint>();
        public static int Triggered, Quit, Found, Moved, Left, Blocked, Skipped;
        static string lastBlock = "";
        static int hourQuit, hourMove; static uint hourStart, nextLog;
        static readonly string[] StageName = { "", "待辞职", "已辞职·找工作", "待搬走" };

        public static void Reset() { lock (map) map.Clear(); Triggered = Quit = Found = Moved = Left = Blocked = Skipped = 0; hourQuit = hourMove = 0; lastBlock = ""; }
        static int Today() { try { return (int)(Singleton<SimulationManager>.instance.m_metaData.m_currentDateTime.Ticks / TimeSpan.TicksPerDay); } catch { return 0; } }

        public static void OnTrip(uint c, uint frames, bool broken)
        {
            var s = Settings.I;
            if (broken && !s.CqCountBroken) return;
            float h = Modes.Minutes(frames) / 60f;
            bool bad = h > s.CqHours;
            if (bad && s.CqCityRatio > 1.01f && Core.CityCommute > 0f) bad = frames / 60f > Core.CityCommute * s.CqCityRatio;
            int day = Today();
            St st;
            lock (map)
            {
                if (!map.TryGetValue(c, out st)) { if (!bad) return; st = new St(); map[c] = st; }
                st.LastH = h;
                if (st.Stage != 0) return;
                if (!bad) { st.Streak = 0; if (st.CoolUntil < day) map.Remove(c); return; }
                if (day == st.LastDay) return;
                st.LastDay = day; st.Streak++;
                if (st.Streak < (int)s.CqDays || day < st.CoolUntil) return;
                st.Streak = 0;
                if (Singleton<SimulationManager>.instance.m_randomizer.Int32(100u) >= (int)s.CqPct) return;
                st.Stage = (byte)(st.Quits >= (int)s.CqMaxQuits ? 3 : 1); st.StageDay = day; Triggered++;
            }
        }

        public static string Tag(uint c)
        {
            St st; lock (map) { if (!map.TryGetValue(c, out st)) return null; }
            var s = Settings.I;
            if (st.Stage == 0) return st.Streak > 0 ? $"太远 {st.Streak}/{(int)s.CqDays} 天" : null;
            if (st.Stage == 2) return $"{StageName[2]}第 {Today() - st.StageDay + 1} 天";
            return StageName[st.Stage];
        }

        static void Block(uint c, string why)
        {
            Blocked++; lastBlock = why;
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            if (frame < nextLog) return; nextLog = frame + 4096;
            Debug.Log($"[StaffRequired] 通勤太远·被拦下：{Singleton<CitizenManager>.instance.GetCitizenName(c) ?? "市民"} {why}，不走（累计拦下 {Blocked}）");
        }
        static void Log(string msg)
        {
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            if (frame < nextLog) return; nextLog = frame + 4096;
            Debug.Log("[StaffRequired] 通勤太远·" + msg);
        }

        public static void Tick()
        {
            var s = Settings.I; if (!s.CqOn) return;
            var sm = Singleton<SimulationManager>.instance; uint frame = sm.m_currentFrameIndex;
            if ((frame & 63) != 0) return;
            if (frame - hourStart > (uint)Shift.FramesPerHour) { hourStart = frame; hourQuit = hourMove = 0; }
            int day = Today();
            keys.Clear(); int seeking = 0;
            lock (map) { foreach (var kv in map) { if (kv.Value.Stage != 0) keys.Add(kv.Key); if (kv.Value.Stage == 2) seeking++; } if (map.Count > 200000) map.Clear(); }
            if (keys.Count == 0) return;
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var units = cm.m_units.m_buffer;
            var bm = Singleton<BuildingManager>.instance; var bs = bm.m_buildings.m_buffer;
            int totalHired = Stats.TotalHired();
            int cool = (int)s.CqCooldownDays;
            for (int n = 0; n < keys.Count && n < 256; n++)
            {
                uint c = keys[n]; St st; lock (map) { if (!map.TryGetValue(c, out st)) continue; }
                if ((cits[c].m_flags & Citizen.Flags.Created) == 0 || cits[c].Dead) { lock (map) map.Remove(c); continue; }
                ushort wb = cits[c].m_workBuilding, hb = cits[c].m_homeBuilding;
                bool atHome = hb != 0 && cits[c].CurrentLocation == Citizen.Location.Home && cits[c].m_instance == 0 && cits[c].m_vehicle == 0;
                string nm = cm.GetCitizenName(c) ?? "市民";
                if (st.Stage == 1)
                {
                    if (wb == 0) { st.Stage = 2; st.StageDay = day; continue; }
                    if (!atHome || hourQuit >= (int)s.CqQuitPerHour) continue;
                    Rec r;
                    if (Stats.TryGet(wb, out r) && r.Wp > 0 && (r.State == 2 || r.Hired * 100 < r.Wp * s.CqMinStaffPct)) { Block(c, $"单位「{bm.GetBuildingName(wb, InstanceID.Empty)}」在编 {r.Hired}/{r.Wp}{(r.State == 2 ? "、已停工" : "")}"); Done(st, day, cool); continue; }
                    if (totalHired > 0 && seeking * 100 > totalHired * s.CqMaxJoblessPct) { Block(c, $"因通勤辞职还没找到工作的已有 {seeking} 人（超过全城员工 {totalHired} 的 {s.CqMaxJoblessPct:0}%）"); Done(st, day, cool); continue; }
                    if (s.CqNeedVacancy && JobHop.NearVacancy((int)cits[c].EducationLevel, bs[hb].m_position, s.CqVacKm, wb) == 0) { st.Stage = 3; st.StageDay = day; Log($"{nm} 家附近 {s.CqVacKm:0.#} 公里内没有同学历空岗 → 准备搬走"); continue; }
                    float km = (bs[hb].m_position - bs[wb].m_position).magnitude / 1000f;
                    cits[c].SetWorkplace(c, 0, 0u);
                    st.Stage = 2; st.StageDay = day; st.Quits++; Quit++; hourQuit++; seeking++;
                    Log($"辞职：{nm} 家到「{bm.GetBuildingName(wb, InstanceID.Empty)}」{km:0.0} 公里，连续 {(int)s.CqDays} 天单程超过 {s.CqHours:0.#} 小时（最近 {st.LastH:0.0} 小时）→ 辞职找近的（本小时 {hourQuit}/{(int)s.CqQuitPerHour}，累计 {Quit}）");
                }
                else if (st.Stage == 2)
                {
                    if (wb != 0) { Found++; Done(st, day, cool); Log($"{nm} 找到新工作「{bm.GetBuildingName(wb, InstanceID.Empty)}」（累计 {Found}）"); continue; }
                    if (day - st.StageDay >= (int)s.CqSeekDays) { st.Stage = 3; st.StageDay = day; }
                }
                else if (st.Stage == 3)
                {
                    if (hb == 0) { lock (map) map.Remove(c); continue; }
                    if (st.Tried && hb != st.HomeAtTry) { Moved++; Done(st, day, cool); Log($"{nm} 在城里换了住处（累计 {Moved}）"); continue; }
                    if (!atHome || hourMove >= (int)s.CqMovePerHour) continue;
                    uint unit = bs[hb].FindCitizenUnit(CitizenUnit.Flags.Home, c);
                    bool head = unit != 0 && (units[unit].m_citizen0 == c || units[unit].m_citizen1 == c);
                    bool family = head && s.CqWholeFamily;
                    bool leave = (st.Tried && day - st.StageDay >= (int)s.CqForceLeaveDays) || (!st.Tried && sm.m_randomizer.Int32(100u) < (int)s.CqLeavePct);
                    if (leave)
                    {
                        int k = 0;
                        if (family) { for (int i = 0; i < 5; i++) { uint m = units[unit].GetCitizen(i); if (m != 0 && m != c) { cm.ReleaseCitizen(m); k++; } } }
                        cm.ReleaseCitizen(c); k++;
                        Left += k; hourMove += k; lock (map) map.Remove(c);
                        Log($"离开城市：{nm}{(family ? $" 一家 {k} 口" : "")}（{(st.Tried ? "换住处没搬成" : "抽中离城")}；累计离城 {Left} 人）");
                    }
                    else if (!st.Tried)
                    {
                        var ai = cits[c].GetCitizenInfo(c)?.m_citizenAI as ResidentAI;
                        if (ai == null) { Skipped++; Done(st, day, cool); continue; }
                        int size = 0; if (family) for (int i = 0; i < 5; i++) { uint m = units[unit].GetCitizen(i); if (m != 0 && !cits[m].Dead) size++; }
                        if (family) ai.TryMoveFamily(c, ref cits[c], Mathf.Max(1, size)); else ai.TryMoveAwayFromHome(c, ref cits[c]);
                        st.Tried = true; st.HomeAtTry = hb; st.StageDay = day; hourMove++;
                        Log($"找新住处：{nm}{(family ? $" 一家 {size} 口" : "")}（{(int)s.CqForceLeaveDays} 天没搬成就离开城市）");
                    }
                }
            }
        }

        static void Done(St st, int day, int cool) { st.Stage = 0; st.Streak = 0; st.Tried = false; st.CoolUntil = day + cool; }

        public static string Summary()
        {
            int[] n = new int[4]; lock (map) foreach (var kv in map) n[kv.Value.Stage]++;
            var s = Settings.I;
            return $"通勤太远（{(s.CqOn ? "开" : "关，只计天数")}，超过 {s.CqHours:0.#} 小时 × 连续 {(int)s.CqDays} 天）：正在计天数 {n[0]} 人，待辞职 {n[1]}，找工作中 {n[2]}，待搬走 {n[3]}；累计 触发 {Triggered}、辞职 {Quit}、找到新工作 {Found}、换住处 {Moved}、离城 {Left} 人、被拦下 {Blocked}{(lastBlock.Length > 0 ? "（最近：" + lastBlock + "）" : "")}";
        }
    }

    // ---------------- 就近换工作（0.5.0） ----------------
    // 空岗从哪来：建筑缺人时挂 TransferManager 的 incoming Worker0–3 报价（带位置）；市民找工作挂 outgoing、只挂自己学历那一档（UpdateWorkplace 反汇编核过）。
    // 报价每轮匹配后就清空，所以每 64 帧采一次样，攒成「最近 4096 帧见过的空岗」。
    // 换法：在家、直线超过 N 公里、附近同学历空岗近 X% → Citizen.SetWorkplace(id, 0, 0)（原版楼被拆时也是这么解雇的），之后由原版重新找工作；距离分量调大后，就会优先配到近处。
    public static class JobHop
    {
        struct Vac { public ushort B; public Vector3 P; public uint Seen; }
        static readonly List<Vac>[] vacs = { new List<Vac>(), new List<Vac>(), new List<Vac>(), new List<Vac>() };
        static readonly Dictionary<uint, uint> lastHop = new Dictionary<uint, uint>();
        static FieldInfo fOffers, fCount;
        static uint scan = 1, hourStart; static int hourHops; static uint nextLog;
        public static int Hops, LastSample;
        public static void Reset() { foreach (var l in vacs) l.Clear(); lastHop.Clear(); Hops = 0; hourHops = 0; scan = 1; }

        public static void Tick()
        {
            var s = Settings.I; if (!s.JobHopOn && !s.CqOn) return;
            var sm = Singleton<SimulationManager>.instance; uint frame = sm.m_currentFrameIndex;
            if ((frame & 63) == 0) Sample(frame);   // 0.7.0：「通勤太远」也要用空岗样本
            if (!s.JobHopOn) return;
            if ((frame & 15) != 0) return;
            if (frame - hourStart > (uint)Shift.FramesPerHour) { hourStart = frame; hourHops = 0; }
            if (hourHops >= (int)s.JobHopPerHour) return;
            var cm = Singleton<CitizenManager>.instance; var cits = cm.m_citizens.m_buffer; var bs = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            float minM = s.JobHopKm * 1000f, keep = 1f - Mathf.Clamp(s.JobHopGain, 10f, 90f) / 100f;
            uint cool = (uint)(Mathf.Clamp(s.JobHopCooldownDays, 1f, 30f) * 65536f * DaySlow.K);   // 0.7.0 修：一天变慢后一个游戏日的帧数也变多，原来「3 天」实际只有 1.5 天
            const Citizen.Flags skip = Citizen.Flags.Dead | Citizen.Flags.Sick | Citizen.Flags.Arrested | Citizen.Flags.Evacuating | Citizen.Flags.MovingIn | Citizen.Flags.Student | Citizen.Flags.Tourist | Citizen.Flags.DummyTraffic;
            for (int n = 0; n < 2048; n++)
            {
                uint c = scan++; if (scan >= cits.Length) scan = 1;
                if ((cits[c].m_flags & Citizen.Flags.Created) == 0 || (cits[c].m_flags & skip) != 0) continue;
                ushort wb = cits[c].m_workBuilding, hb = cits[c].m_homeBuilding;
                if (wb == 0 || hb == 0 || cits[c].CurrentLocation != Citizen.Location.Home || cits[c].m_instance != 0 || cits[c].m_vehicle != 0) continue;
                Vector3 home = bs[hb].m_position; float d = VecXZ(home, bs[wb].m_position);
                if (d < minM) continue;
                uint lh; if (lastHop.TryGetValue(c, out lh) && frame - lh < cool) continue;
                int lv = (int)cits[c].EducationLevel; if (lv < 0 || lv > 3) continue;
                float best = d * keep; ushort bestB = 0;
                foreach (var v in vacs[lv])
                {
                    if (v.B == wb || frame - v.Seen > 4096) continue;
                    float dv = VecXZ(home, v.P); if (dv < best) { best = dv; bestB = v.B; }
                }
                if (bestB == 0) continue;
                cits[c].SetWorkplace(c, 0, 0u);
                lastHop[c] = frame; Hops++; hourHops++;
                if (frame >= nextLog)
                {
                    nextLog = frame + 4096;
                    string nm = cm.GetCitizenName(c) ?? "市民"; var bm = Singleton<BuildingManager>.instance;
                    Debug.Log($"[StaffRequired] 就近换工作：{nm} 家到「{bm.GetBuildingName(wb, InstanceID.Empty)}」{d / 1000f:0.0} 公里，家附近 {best / 1000f:0.0} 公里的「{bm.GetBuildingName(bestB, InstanceID.Empty)}」有空岗 → 辞职重新找（累计 {Hops}，本小时 {hourHops}；空岗样本 {vacs[0].Count}/{vacs[1].Count}/{vacs[2].Count}/{vacs[3].Count}）");
                }
                if (hourHops >= (int)s.JobHopPerHour) break;
            }
            if (lastHop.Count > 200000) lastHop.Clear();
        }

        static float VecXZ(Vector3 a, Vector3 b) { float x = a.x - b.x, z = a.z - b.z; return Mathf.Sqrt(x * x + z * z); }
        // 0.7.0 给「通勤太远」用：家附近 km 公里内有没有同学历空岗（不算现单位）；返回最近那栋，没有返回 0
        public static ushort NearVacancy(int lv, Vector3 home, float km, ushort exclude)
        {
            if (lv < 0 || lv > 3) return 0; uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            float best = km * 1000f; ushort bb = 0;
            foreach (var v in vacs[lv]) { if (v.B == exclude || frame - v.Seen > 4096) continue; float d = VecXZ(home, v.P); if (d < best) { best = d; bb = v.B; } }
            return bb;
        }

        static void Sample(uint frame)
        {
            var tm = Singleton<TransferManager>.instance;
            if (fOffers == null) { fOffers = typeof(TransferManager).GetField("m_incomingOffers", BindingFlags.Instance | BindingFlags.NonPublic); fCount = typeof(TransferManager).GetField("m_incomingCount", BindingFlags.Instance | BindingFlags.NonPublic); }
            var offers = fOffers?.GetValue(tm) as TransferManager.TransferOffer[]; var counts = fCount?.GetValue(tm) as ushort[];
            if (offers == null || counts == null) return;
            var bs = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            int got = 0;
            for (int lv = 0; lv < 4; lv++)
            {
                var list = vacs[lv];
                list.RemoveAll(v => frame - v.Seen > 4096 || (bs[v.B].m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created);
                int mat = (int)TransferManager.TransferReason.Worker0 + lv;
                for (int pr = 0; pr < 8; pr++)
                {
                    int k = mat * 8 + pr; if (k >= counts.Length) continue;
                    int cnt = counts[k];
                    for (int i = 0; i < cnt; i++)
                    {
                        var o = offers[k * 256 + i]; ushort b = o.Building; if (b == 0) continue;
                        int idx = list.FindIndex(v => v.B == b);
                        var nv = new Vac { B = b, P = o.Position, Seen = frame };
                        if (idx >= 0) list[idx] = nv; else list.Add(nv);
                        got++;
                    }
                }
            }
            if (got > 0) LastSample = got;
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
            // 0.6.4（用户 2026-12-21「原版有等太久就不等的机制，就没必要画蛇添足」）：整段停用。
            //   原版 HumanAI.SimulationStep（IL_0522–IL_0679，2026-12-21 反汇编核过）：候车（WaitingTransport）时 m_waitCounter 每步 1/2 几率 +1，
            //   到 255 先标 BoredOfWaiting 并清零，再到 255 就清掉候车标志、调 InvalidPath 重新找路（可能改走路/换方式）
            return;
#pragma warning disable CS0162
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
        public static int TotalHired() { int n = 0; lock (recs) foreach (var kv in recs) n += kv.Value.Hired; return n; }
        public static void Put(ushort id, Rec r)
        {
            lock (recs) recs[id] = r;
            if (DateTime.Now >= nextLog) { nextLog = DateTime.Now.AddMinutes(2); Debug.Log(Summary(false)); }
        }
        public static void Error(Exception e) { if (errors++ < 5) Debug.LogWarning("[StaffRequired] 内部异常（来自游戏或其他 mod，已原样抛出）: " + e.GetType().Name + " " + e.Message); }

        public static string Line(ushort id, Rec r) =>
            $"{r.Name}（{Cats.Names[r.Cat].Split('（')[0]}）有效人手 {r.Eff * 100:0}% 等效预算 {r.Budget:0}% {StateName[r.State]}｜在编 {r.Hired}/{r.Wp} 到岗 {r.Present}（{Settings.I.WindowHours:0} 小时平均 {r.AvgPresent:0.0}）在路上 {r.Commuting}{(Core.CreditOn(r.Cat) ? $"｜余量 {r.Credit:0.0} 小时（每来一人 +{r.PerArrival:0.##}，近 24 小时 {r.Rate:0.0}/{Core.Target(r.Wp, r.Cat):0.#} 人次，累计 {r.Arrivals}）" : "")}｜通勤 {(r.CommuteN > 0 ? Modes.Dur((uint)(r.CommuteSec * 60)) : "未测到")}";

        public static string CommuteDump()
        {
            ushort id = 0; try { id = WorldInfoPanel.GetCurrentInstanceID().Building; } catch { }
            if (id == 0) return "[StaffRequired] 员工通勤：没有选中建筑";
            var sb = new StringBuilder($"[StaffRequired] 员工通勤：{Singleton<BuildingManager>.instance.GetBuildingName(id, InstanceID.Empty)}");
            foreach (var c in Core.Workers(id))
            {
                Commute cm; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(c, out cm) && cm.Work == id;
                sb.Append("\n   ").Append(Singleton<CitizenManager>.instance.GetCitizenName(c)).Append("：").Append(has ? $"{Modes.Dur((uint)(cm.Sec * 60))} {cm.Km:0.0}km {Modes.Describe(cm)} → {Modes.Advice(cm)}" : "还没测到");
            }
            return sb.ToString();
        }

        public static string Summary(bool all)
        {
            int[] n = new int[4]; var list = new List<KeyValuePair<ushort, Rec>>();
            lock (recs) foreach (var kv in recs) { n[kv.Value.State]++; list.Add(kv); }
            var s = Settings.I;
            string clock = ""; try { var sm = Singleton<SimulationManager>.instance; float h = sm.m_currentDayTimeHour; clock = $"昼夜时钟 {(int)h:00}:{(int)((h % 1f) * 60):00}（{(sm.m_isNightTime ? "夜里" : "白天")}），"; } catch { }
            var sb = new StringBuilder($"[StaffRequired] 统计：{clock}涉及 {list.Count} 栋，正常 {n[0]}，降效 {n[1]}，停工 {n[2]}，未启用类型 {n[3]}（口径={(s.Mode == 0 ? "在编" : s.Mode == 1 ? "到岗绝对" : "到岗对比全城")}，全城平均到岗率 {(Core.CityAtt < 0 ? "标定中" : (Core.CityAtt * 100).ToString("0") + "%")}，商业工业办公 {s.StopBelowPercent}%/{s.FullAtPercent}%，城市服务 {s.SvcStop}%/{s.SvcFull}%{(s.Bonus ? "，加成上限 " + s.MaxBudget + "%" : "")}；排班 {(s.ShiftOn ? Shift.Count + " 班，累计 出门上班 " + Shift.Sent + " / 当班留岗 " + Shift.Held + " / 下班回家 " + Shift.Home + " / 不在班挡住 " + Shift.Hidden : "关")}；停工楼放行上班 {Patcher.ActiveLent} 次；停工楼留住员工 {Patcher.KeptStaff} 次；上班寻路失败 {PathFail.Total} 次；上班半路中断 {CommuteBreak.Total} 次；就近换工作 {(s.JobHopOn ? JobHop.Hops + " 人（距离分量 ×" + s.JobDistWeight.ToString("0") + "）" : "关")}）");
            // 0.6.2 续时实测：Rate = 近 24 游戏小时进楼人次（指数衰减；读档时从达标值起步，头一天偏向设置值）
            if (s.PrivCredit && s.Mode == 1)
            {
                double[] rate = new double[5], wpS = new double[5], hired = new double[5]; int[] cnt = new int[5], stop = new int[5];
                foreach (var kv in list) { var r = kv.Value; if (!Core.CreditOn(r.Cat) || r.Wp <= 0) continue; int g = Core.Group(r.Cat); rate[g] += r.Rate; wpS[g] += r.Wp; hired[g] += r.Hired; cnt[g]++; if (r.State == 2) stop[g]++; }
                sb.Append("\n   续时实测（近 24 游戏小时；读档后头一天偏向设置值）：");
                for (int g = 0; g < 5; g++)
                {
                    if (cnt[g] == 0) continue;
                    float a = Mathf.Clamp(s.CreditTargetPct, 1f, 100f);
                    double perWp = rate[g] / wpS[g], perHired = hired[g] > 0 ? rate[g] / hired[g] : 0;
                    sb.Append($"{Core.GroupName[g]} {cnt[g]} 栋停工 {stop[g]}，每岗每天进楼 {perWp:0.00} 次（每个在编 {perHired:0.00} 次{(perHired > 0.001 ? "≈" + (1 / perHired).ToString("0.#") + " 天一次" : "")}），每人续航 {100f / a:0.#} 岗位天 → 30 岗每人续 {24f / (30f * a / 100f):0.#} 小时；");
                }
            }
            sb.Append("\n   ").Append(CommuteQuit.Summary());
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
        UILabel title, body, mini; UIButton collapseBtn; UIDragHandle drag;
        readonly List<UIComponent> fixedParts = new List<UIComponent>();
        float next, nextLog; ushort lastId; Sizer resize; UIButton sizer;
        bool showList; UIButton listBtn; readonly List<UIButton> rows = new List<UIButton>(); readonly List<uint> rowCit = new List<uint>();
        // 0.7.1 运营余量条（用户 2026-12-25「弄个进度条，不要纯字」）：余量每游戏小时往下掉，有员工进楼就往上续一截，满格 = 最多能攒的小时数
        UIPanel barBg, barFill; UILabel barText; ushort barId; float barLast = -1f, bumpAmt; float bumpUntil;
        const float BarY = 40f, BarH = 20f, BodyY = 66f;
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
            body = AddUIComponent<UILabel>(); body.isInteractive = false; body.textScale = 0.75f; body.relativePosition = new Vector3(12, BodyY);
            body.autoSize = false; body.wordWrap = true; body.width = 356; body.height = 230;
            barBg = AddUIComponent<UIPanel>(); barBg.backgroundSprite = "GenericPanelWhite"; barBg.color = new Color32(40, 44, 52, 255);
            barBg.relativePosition = new Vector3(12, BarY); barBg.size = new Vector2(356, BarH);
            barBg.tooltip = "运营余量：每过 1 游戏小时往下掉 1 小时；有员工进楼就往上续一截（▲）。\n掉到 0 就停工。满格 = 设置里「余量最多攒几小时」。";
            barFill = barBg.AddUIComponent<UIPanel>(); barFill.backgroundSprite = "GenericPanelWhite"; barFill.isInteractive = false;
            barFill.relativePosition = new Vector3(2, 2); barFill.size = new Vector2(0, BarH - 4);
            barText = barBg.AddUIComponent<UILabel>(); barText.isInteractive = false; barText.textScale = 0.7f; barText.relativePosition = new Vector3(6, 4);
            barText.textColor = Color.white; barText.outlineColor = Color.black; barText.useOutline = true;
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
            body.width = width - 24; body.height = Mathf.Max(60, height - BodyY - 20);   // 0.6.8 删了底部图例（用户 2026-12-22「model 底下这些字可以删了」），正文和列表往下占满
            if (barBg != null) barBg.width = width - 24;
            int nRows = Mathf.Clamp((int)((height - 60) / 19), 3, rows.Count);
            for (int i = 0; i < rows.Count; i++) { rows[i].width = width - 24; if (i >= nRows) rows[i].isVisible = false; }
            visibleRows = nRows;
            sizer.relativePosition = new Vector3(width - 20, height - 20);
        }
        int visibleRows = 12;
        // 员工列表：状态顺序 = WorkState.Name（工作中/来上班/下班中/在家/在外面/其他）
        static readonly int[] StateRank = { 0, 1, 2, 3, 4, 5 };
        static readonly Color[] StateColor = { new Color(0.45f, 1f, 0.45f), new Color(0.55f, 0.8f, 1f), new Color(0.7f, 0.7f, 0.7f), Color.white, new Color(1f, 0.88f, 0.55f), new Color(0.82f, 0.82f, 0.82f) };

        void ApplyCollapse()
        {
            bool col = Settings.I.PanelCollapsed;
            body.isVisible = !col && !showList; mini.isVisible = col; if (listBtn != null) listBtn.isVisible = !col;
            if (barBg != null) barBg.isVisible = !col && !showList;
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
            var czs = Singleton<CitizenManager>.instance;
            foreach (var c in ws)
            {
                // 0.5.4（用户 2026-12-20）：按状态分组，工作中在最上面；组内：来上班按进度高的在前，其余按通勤时间长的在前
                int stg = WorkState.Of(c, czs.m_citizens.m_buffer, czs.m_instances.m_buffer);
                Commute cm; Trip tr; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(c, out cm) && cm.Work == bid; lock (Core.Trips) Core.Trips.TryGetValue(c, out tr);
                float inner = stg == 1 ? Mathf.Max(0, WorkState.Progress(c, czs.m_citizens.m_buffer, czs.m_instances.m_buffer)) / 101f
                    : Mathf.Clamp01((has ? cm.Sec : tr != null ? (Singleton<SimulationManager>.instance.m_currentFrameIndex - tr.Start) / 60f : 0f) / 100000f);
                order.Add(new KeyValuePair<float, uint>(-(StateRank[stg] * 10f) + inner, c));   // 大的在前
            }
            order.Sort((a, b) => b.Key.CompareTo(a.Key));
            var cmg = Singleton<CitizenManager>.instance;
            for (int i = 0; i < rows.Count; i++)
            {
                bool show = i < order.Count && i < visibleRows; rows[i].isVisible = show; rowCit[i] = show ? order[i].Value : 0;
                if (!show) continue;
                uint c = order[i].Value; string nm = cmg.GetCitizenName(c) ?? "市民";
                Commute cm; Trip tr; bool has; lock (Core.Lasts) has = Core.Lasts.TryGetValue(c, out cm) && cm.Work == bid; lock (Core.Trips) Core.Trips.TryGetValue(c, out tr);
                string line;
                var cz = Singleton<CitizenManager>.instance; string wst = WorkState.Text(c, cz.m_citizens.m_buffer, cz.m_instances.m_buffer);
                nm = $"[{wst}] " + nm;
                if (Settings.I.ShiftOn && Shift.IsShiftBuilding(bid)) nm += $"（{Shift.Name(c)}）";
                if (tr != null) { int pc = WorkState.Progress(c, cz.m_citizens.m_buffer, cz.m_instances.m_buffer); string ph = WorkState.Phase(c, cz.m_citizens.m_buffer, cz.m_instances.m_buffer); line = $"{nm}　正在路上{(ph != null ? "，" + ph : pc >= 0 ? $" 已走 {pc}%" : "")}，用时 {Modes.Dur(Singleton<SimulationManager>.instance.m_currentFrameIndex - tr.Start)}（{Modes.Name[tr.Cur]}）"; }
                else if (has) line = $"{nm}　{Modes.Dur((uint)(cm.Sec * 60))} {cm.Km:0.0}km　{Modes.Describe(cm)}　→ {Modes.Advice(cm)}";
                else line = $"{nm}　还没测到通勤";
                rows[i].text = line;
                int stc = WorkState.Of(c, cz.m_citizens.m_buffer, cz.m_instances.m_buffer);
                rows[i].textColor = StateColor[stc];
                if (has && cm.Sec > Settings.I.SlowSec && stc != 0) rows[i].text += "　【慢】";
                string cq = CommuteQuit.Tag(c); if (cq != null) rows[i].text += "　【" + cq + "】";   // 0.7.0   // 慢通勤不再靠颜色，改成文字标记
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
            CitTrace.Selected = id;
            Rec r; bool has = id != 0 && Stats.TryGet(id, out r) && r.Wp > 0;
            if (!has || !s.ShowPanel || (Cats.IsPrivate(Stats.TryGet(id, out r) ? r.Cat : 0) && !s.PanelPrivate)) { if (isVisible) isVisible = false; return; }
            Stats.TryGet(id, out r);
            if (!isVisible) isVisible = true;
            string[] st = { "正常", "降效", "停工", "这类建筑未启用" };
            title.text = r.Name;
            mini.text = $"有效人手 {r.Eff * 100:0}% · {st[r.State]}";
            float barPct = UpdateBar(id, r, s, st);
            mini.text += $" · {(Core.CreditOn(r.Cat) ? "运营余量" : "运行状态")} {barPct:0}%";
            var d = Singleton<DistrictManager>.instance.m_districts.m_buffer[0];
            int u0 = (int)d.m_educated0Data.m_finalUnemployed, u1 = (int)d.m_educated1Data.m_finalUnemployed, u2 = (int)d.m_educated2Data.m_finalUnemployed, u3 = (int)d.m_educated3Data.m_finalUnemployed;
            var sb = new StringBuilder();
            sb.Append($"类型：{Cats.Names[r.Cat]}\n");
            sb.Append($"岗位 {r.Wp}：无学历 {r.Wp0}　小学 {r.Wp1}　中学 {r.Wp2}　大学 {r.Wp3}\n");
            sb.Append($"在编 {r.Hired}：无学历 {r.Ed0}　小学 {r.Ed1}　中学 {r.Ed2}　大学 {r.Ed3}\n");
            { var wsc = Core.Workers(id); var cc = Singleton<CitizenManager>.instance; int[] k = new int[WorkState.Name.Length]; foreach (var w in wsc) k[WorkState.Of(w, cc.m_citizens.m_buffer, cc.m_instances.m_buffer)]++;
              sb.Append($"员工此刻：工作中 {k[0]}　来上班 {k[1]}　下班中 {k[2]}　在家 {k[3]}　在外面 {k[4]}\n"); }
            sb.Append($"到岗 {r.Present}　本楼到岗率 {r.Att * 100:0}%（平滑 {r.AttS * 100:0}%）\n");
            bool svcB = !Cats.IsPrivate(r.Cat), shiftB = svcB && s.ShiftOn && Shift.IsShiftCat(r.Cat);
            if (shiftB) sb.Append($"排班：{Shift.Count} 班，本班岗位约 {r.Wp / Shift.Count}，有效人手 = 到岗 ÷ 本班岗位\n");
            if (s.Mode == 2)
            {
                if (Core.CityAtt >= 0 && Core.CityAtt * 100 < s.MinCityAtt) sb.Append($"⚠ 全城平均到岗率只有 {Core.CityAtt * 100:0}%：全局问题（作息/步速），暂不按到岗扣\n");
                sb.Append($"全城平均到岗率 {(Core.CityAtt < 0 ? "标定中" : (Core.CityAtt * 100).ToString("0") + "%")}，容差线 {(Core.CityAtt < 0 ? "-" : (Core.CityAtt * s.AttTolerance).ToString("0") + "%")}；全城平均通勤 {(Core.CityCommute < 0 ? "标定中" : Modes.Dur((uint)(Core.CityCommute * 60)))}\n");
            }
            sb.Append($"平均通勤：{(r.CommuteN > 0 ? Modes.Dur((uint)(r.CommuteSec * 60)) + "（游戏时间，最近 " + r.CommuteN + " 次）" : "还没测到")}\n");
            if (Core.CreditOn(r.Cat))
                sb.Append($"来一人续一段：余量 {r.Credit:0.0} 小时（每进楼一人 +{r.PerArrival:0.##} 小时，最多攒 {Mathf.Max(s.PrivCreditCap, r.PerArrival):0}）；近 24 小时进楼 {r.Rate:0.0} 人次，达标 {Core.Target(r.Wp, r.Cat):0.#}（岗位 {r.Wp} ÷ 每人续航 {100f / Core.Avg(r.Cat):0.#}，在编 {r.Hired}）→ 等效预算 {r.Budget:0}% · {st[r.State]}\n");
            else
                sb.Append($"有效人手 {r.Eff * 100:0}% → 等效预算 {r.Budget:0}% · {st[r.State]}（停工线 {(svcB ? s.SvcStop : s.StopBelowPercent)}%，满效线 {(svcB ? s.SvcFull : s.FullAtPercent)}%）\n");
            sb.Append($"全城失业：无学历 {u0}　小学 {u1}　中学 {u2}　大学 {u3}\n");
            // 诊断
            var why = new List<string>();
            if (r.State == 3) why.Add("这类建筑在设置里没启用，不扣");
            else
            {
                if (r.Hired < r.Wp * 0.5f)
                {
                    if (r.Wp3 > r.Ed3 && u3 == 0) why.Add("招不到大学学历（全城没有失业的大学生）");
                    if (r.Wp2 > r.Ed2 && u2 + u3 == 0) why.Add("招不到中学学历");
                    if (u0 + u1 + u2 + u3 == 0) why.Add("全城没有失业者，招不到人");
                    if (why.Count == 0) why.Add("缺人：在编不到一半（可能是刚建好、或附近没人住）");
                }
                if (s.Mode == 2 && r.Rel < 1f) why.Add($"对比全城：平滑到岗率是全城平均的 {r.AttS / Mathf.Max(Core.CityAtt, 0.01f) * 100:0}%（容差 {s.AttTolerance:0}%）");
                if (r.State != 0 && r.Hired > 0)
                {
                    // 0.5.3：员工出门上班却寻路失败（走不到这栋楼）——最常见是楼只接在没有人行道的路上
                    int pf; uint pfAt; if (PathFail.Get(id, out pf, out pfAt) && r.CommuteN == 0)
                        why.Add($"员工出门上班 {pf} 次找不到路（寻路失败，最近一次 {Modes.Dur(Singleton<SimulationManager>.instance.m_currentFrameIndex - pfAt)} 前）：多半是这栋楼没有人行道连到住宅区，走路的人到不了——给它接一条带人行道的路，或修步行道/公交");
                    int brk = CommuteBreak.Recent(id);
                    if (brk > 0 && r.CommuteN == 0) why.Add($"最近 {brk} 人上班走到半路就不来了（回家或去了别处，日志里有「上班中断」明细）");
                    // 0.4.0：路上一个人都没有 = 作息/班次原因，不是交通；有人在路上且通勤长才怪交通
                    if (r.Present == 0 && r.Commuting == 0) why.Add(shiftB ? "此刻没人在岗、也没人在路上：可能刚换班，或本班的人还没出门" : "此刻没人在岗、也没人在路上：是原版作息（下班时间），不是交通问题");
                    else if (r.Commuting > 0 && r.CommuteN > 0 && r.CommuteSec > s.SlowSec) why.Add($"{r.Commuting} 人在路上，平均通勤 {Modes.Dur((uint)(r.CommuteSec * 60))}：交通慢，检查道路、公交");
                    else if (r.Commuting > 0) why.Add($"{r.Commuting} 人在路上，还没到");
                }
            }
            sb.Append("诊断：").Append(why.Count > 0 ? string.Join("；", why.ToArray()) : "没有发现问题");
            // 通勤方式占比（最近测到的员工；只算去本楼的那次通勤）
            var wsx = Core.Workers(id); uint[] mt = new uint[6]; int mn = 0; var slowList = new List<string>();
            foreach (var c in wsx) { Commute cm; bool got; lock (Core.Lasts) got = Core.Lasts.TryGetValue(c, out cm); if (!got || cm.Work != id) continue; mn++; mt[Modes.Main(cm.T)]++; if (cm.Sec > s.SlowSec && slowList.Count < 5) slowList.Add($"{Singleton<CitizenManager>.instance.GetCitizenName(c)} {Modes.Dur((uint)(cm.Sec * 60))} {Modes.Name[Modes.Main(cm.T)]} {cm.Km:0.0}km：{Modes.Advice(cm)}"); }
            if (mn > 0) { sb.Append($"\n通勤方式（{mn} 人）："); for (int m = 0; m < 6; m++) if (m != 1 && mt[m] > 0) sb.Append($"{Modes.Name[m]} {mt[m] * 100 / mn}%　"); }
            body.text = sb.ToString();
            body.isVisible = !showList && !s.PanelCollapsed;
            listBtn.text = showList ? "返回概况" : "员工通勤";
            if (showList && !s.PanelCollapsed) FillList(id); else foreach (var b in rows) b.isVisible = false;
            if (s.LogSelected && (id != lastId || Time.realtimeSinceStartup >= nextLog))
            {
                lastId = id; nextLog = Time.realtimeSinceStartup + 5f;
                var smx = Singleton<SimulationManager>.instance;
                string core = $"{Stats.Line(id, r)}｜岗位 {r.Wp0}/{r.Wp1}/{r.Wp2}/{r.Wp3} 在编学历 {r.Ed0}/{r.Ed1}/{r.Ed2}/{r.Ed3}｜{string.Join("；", why.ToArray())}" + (slowList.Count > 0 ? "｜慢通勤：" + string.Join("；", slowList.ToArray()) : "");
                // 0.5.5：来上班却 0% 的人，把实体标志写出来，下次看日志就知道卡在哪一步
                var zl = new List<string>(); var czx = Singleton<CitizenManager>.instance;
                foreach (var c in wsx)
                {
                    if (zl.Count >= 5) break;
                    if (WorkState.Of(c, czx.m_citizens.m_buffer, czx.m_instances.m_buffer) != 1 || WorkState.Progress(c, czx.m_citizens.m_buffer, czx.m_instances.m_buffer) > 0) continue;
                    ushort ii = czx.m_citizens.m_buffer[c].m_instance;
                    zl.Add($"{czx.GetCitizenName(c)}（{WorkState.Phase(c, czx.m_citizens.m_buffer, czx.m_instances.m_buffer) ?? "0%"}，实体标志 0x{(ii != 0 ? (uint)czx.m_instances.m_buffer[ii].m_flags : 0u):X}，车 {czx.m_citizens.m_buffer[c].m_vehicle}，出发楼 {(ii != 0 ? czx.m_instances.m_buffer[ii].m_sourceBuilding : 0)}）");
                }
                if (zl.Count > 0) core += "｜进度 0%：" + string.Join("；", zl.ToArray());
                // 0.4.0：内容没变就不重复写（原来每 5 秒一行一模一样的，刷屏）；最多 60 秒补写一次；0.5.2：游戏暂停（帧没动）时不补写
                uint fnow = smx.m_currentFrameIndex;
                if (fnow != lastLoggedFrame && (core != lastLogged || Time.realtimeSinceStartup >= lastLoggedAt + 60f))
                {
                    lastLogged = core; lastLoggedAt = Time.realtimeSinceStartup; lastLoggedFrame = fnow;
                    Debug.Log($"[StaffRequired] 岗位诊断（{(int)smx.m_currentDayTimeHour:00}:{(int)((smx.m_currentDayTimeHour % 1f) * 60):00} {(smx.m_isNightTime ? "夜" : "昼")}）：{core}｜全城失业 {u0}/{u1}/{u2}/{u3}");
                }
            }
        }
        string lastLogged = ""; float lastLoggedAt; uint lastLoggedFrame;

        // 返回条上显示的百分比。来一人续一段的楼：余量 ÷ 最多能攒的小时；其余：等效预算
        float UpdateBar(ushort id, Rec r, Settings s, string[] st)
        {
            bool credit = Core.CreditOn(r.Cat);
            float cap = Mathf.Max(1f, Mathf.Max(s.PrivCreditCap, r.PerArrival));
            float frac = credit ? Mathf.Clamp01(r.Credit / cap) : Mathf.Clamp01(r.Budget / 100f);
            if (id != barId) { barId = id; barLast = -1f; bumpUntil = 0f; }
            if (credit && barLast >= 0f && r.Credit > barLast + 0.01f) { bumpAmt = r.Credit - barLast; bumpUntil = Time.realtimeSinceStartup + 3f; }
            barLast = credit ? r.Credit : -1f;
            bool bump = credit && Time.realtimeSinceStartup < bumpUntil;
            Color32 c = r.State == 3 ? new Color32(120, 120, 120, 255) : bump ? new Color32(90, 200, 255, 255)
                : frac >= 0.5f ? new Color32(80, 200, 90, 255) : frac >= 0.2f ? new Color32(235, 190, 50, 255) : new Color32(220, 70, 60, 255);
            barFill.color = c;
            barFill.width = Mathf.Max(0f, (barBg.width - 4f) * frac); barFill.height = BarH - 4f;
            float pct = frac * 100f;
            if (credit)
                barText.text = r.State == 2 || r.Credit <= 0f ? $"运营余量 0%　已停工，等员工进楼"
                    : $"运营余量 {pct:0}%　还能开 {r.Credit:0.0} 小时" + (bump ? $"　▲ +{bumpAmt:0.##} 小时（有人进楼）" : $"　进 1 人 +{r.PerArrival:0.##}");
            else
                barText.text = $"运行状态 {pct:0}%（等效预算）· {st[r.State]}";
            barBg.isVisible = !showList && !s.PanelCollapsed;
            return pct;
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
