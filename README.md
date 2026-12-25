# Staff Required / 缺人停工

- [English](#english) — 1. Features · 2. Install · 3. Limits · 4. Next
- [中文](#中文) — 一、功能 · 二、安装 · 三、局限 · 四、下一步

> Cities: Skylines 1.21.2-f5 (offline / non-Steam build). 城市天际线 1.21.2-f5（离线版）. Self-made, personal use. 自制，个人使用。

## English

**Staff Required 0.7.1** — Buildings only work when their staff actually shows up. City services run three shifts; private commercial/industrial/office buildings follow the vanilla day rhythm and keep a carry-over after people leave, so you get morning and evening rush hours.

### 1. Features

- Output follows real attendance; below the stop line the building stops (vanilla 'not enough workers' icon).
- Someone walks in → the building starts immediately; after they leave, output decays by an N-hour average (default 12 h).
- Three-shift rota for city services; 'Red Alert' from Zombie Outbreak calls every service worker in.
- Slows the day/night clock k times (default 2) without slowing vehicles or citizens.
- Fixes vanilla deadlocks: stopped buildings no longer refuse or send away their own staff.
- Prefer jobs near home; far-away workers switch to nearby vacancies.
- Building panel with an operating-reserve bar (drains every game hour, jumps up when a worker arrives; 0 = closed), staff panel (progress %, phase, colours), commuter table (Ctrl+Shift+C), per-citizen trace log, experiment mode.

### 2. Install

Building on section 1, installing is a file copy. Tested on 1.21.2-f5 only.

1. Copy the release folder `StaffRequired` (dll + CitiesHarmony.API.dll if present) to `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`.
2. Requires the Harmony mod (CitiesHarmony) unless the mod is read-only.
3. Enable it in Content Manager → Mods. All settings are in Options → Mod Settings and apply immediately.

### 3. Limits

- Pathfinding failures (no sidewalk to the building) still keep workers away; fix the road.
- Interacts with Realistic Walking Speed and Zombie Outbreak by name lookup; neither is required.

### 4. Next

Report issues with the game's `output_log.txt`; the mod logs with its own prefix.

---

## 中文

**缺人停工 0.7.1**：员工真的到了楼里，楼才干活。城市服务三班倒；老百姓的商业、工业、办公楼按原版作息，人走后靠余量撑一段时间，所以会出现早晚高峰。

### 一、功能

- 产出按真实到岗算，低于停工线就停工（原版「缺工人」图标）。
- 有人进楼立刻开工；人走后按最近 N 小时平均慢慢降（默认 12 小时）。
- 城市服务三班倒；丧尸 mod 的「红色警报」让服务员工全员到岗。
- 一天变慢 k 倍（默认 2），车和人速度不变。
- 修了原版死锁：停工的楼不再拒绝、也不再清走自己的员工。
- 找工作更看重距离；住得远的人家附近有空岗时就近换工作。
- 建筑面板顶部有「运营余量」进度条（每游戏小时往下掉，员工进楼往上续，掉到 0 停工）、员工面板（进度 %、阶段、颜色）、居民通勤表（Ctrl+Shift+C）、逐人追踪日志、自动实验模式。

### 二、安装

承接上一节，安装就是拷文件。只在 1.21.2-f5 上测过。

1. 把发布包里的 `StaffRequired` 文件夹（dll，以及附带的 CitiesHarmony.API.dll）拷到 `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`。
2. 需要先装 Harmony（CitiesHarmony），只读类 mod 除外。
3. 在「内容管理器 → 模组」里勾选。设置都在「选项 → 模组设置」，改了立即生效。

### 三、局限

- 员工寻路失败（楼没有人行道连到住宅区）照样来不了，需要修路。
- 和真实步速、丧尸 mod 按名字联动，都不是必需。

### 四、下一步

遇到问题附上游戏的 `output_log.txt`，本 mod 的日志都带自己的前缀。
