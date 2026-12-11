"use strict";

// 页面只使用同源接口；文件内容与进程输出始终作为文本显示。
const $ = (id) => document.getElementById(id);
const state = {
  token: "", session: {}, environment: null, profiles: [], profile: null,
  mods: [], originalMods: [], files: new Map(), originalFiles: new Map(), probeFile: "", dirty: false,
  jobs: new Map(), logs: new Map(), inFlightPolls: new Map(), selectedJob: "", pollTimer: null, polling: false,
  toolJobs: new Map(), toolVersions: new Map(), validationTimer: null, validationPending: false,
  runs: [], runCache: new Map(), savePerfRunIds: new Set(), evidence: null, command: "", templates: [], builderDoc: null, presence: null, serverStopped: false,
  spPlayer: null, spMods: [], spModsExpanded: false, spJobId: "", spCurrentReport: null, spCurrentRunId: "", spCompareReport: null, spCompareRunId: "", modNameMap: new Map(), lang: "zh"
};
const enDict = {
  "工作空间": "WORKSPACE", "环境与存储": "Environment & Storage", "配置与 MOD": "Profiles & Mods",
  "运行与证据": "Runs & Evidence", "XML 计划工作台": "XML Plan Workbench", "存档性能检测": "Save Performance",
  "HARNESS / 本地控制台": "HARNESS / LOCAL PANEL", "控制台": "Console", "仅限本机 · 离线可用": "Localhost only · Offline",
  "本地服务已连接": "Connected", "本地服务已断开": "Disconnected", "本地服务已停止": "Server Stopped", "正在连接本地服务": "Connecting…",
  "刷新状态": "Refresh", "停止服务": "Stop Server", "服务已停止": "Stopped",
  "☀ 白天模式": "☀ Light", "🌙 夜间模式": "🌙 Dark",
  "确认游戏目录 → 绑定测试数据目录 → 同步 1 号槽位。": "Verify RimWorld path → Bind data folder → Sync Slot 1.",
  "首次上手引导": "Quick Onboarding", "自动配置槽位": "Auto-Setup Slot", "运行首次自测 ↗": "Run Self-Test ↗",
  "确认 RimWorld 1.7 目录": "Locate RimWorld 1.7", "绑定专用数据目录": "Bind Data Directory", "同步 1 号测试槽位": "Sync Test Slot 01",
  "环境已就绪，点击右侧按钮即可运行首次自测。": "Environment is ready. Click the button on the right to run your first self-test.",
  "请先完成下方标注的步骤。": "Complete the highlighted steps below.",
  "测试数据根目录": "Test Data Root", "点击前往配置 ↘": "Configure ↘", "可用测试槽": "Ready Slots",
  "共享游戏池": "Shared Game Pool", "点击修改槽位上限 ↘": "Adjust Capacity ↘", "试跑并发上限": "Max Concurrency",
  "常驻会话同样占用名额": "Warm sessions also use a slot", "点击修改并发上限 ↘": "Adjust Limit ↘",
  "本机目录设置": "Local Paths", "RimWorld 安装目录（只读源）": "RimWorld Directory (Read-Only Source)",
  "自动探测": "Auto-Detect", "Steam 创意工坊目录（Workshop / 294100）": "Steam Workshop Directory (294100)",
  "记住路径": "Remember", "绑定目录": "Bind Folder", "保存并刷新状态": "Save & Refresh",
  "从游戏路径自动配置槽位": "Auto-Sync Slot from Game", "检查游戏基线": "Inspect Baseline",
  "高级：环境原始 JSON 详情": "Advanced: Raw Environment JSON", "运行保护说明": "Isolation Safeguards",
  "不影响日常游玩的游戏和存档。": "Your Steam install and personal saves are never modified.",
  "独立数据目录": "Isolated Data Directory", "所有测试副本、临时文件和运行证据都写入绑定的专用目录，不会改动 Steam 原目录。": "All copies, temp files, and evidence stay inside your bound data folder.",
  "可配置隔离槽位池": "Configurable Isolated Slots", "默认 1 号槽位，按需可扩展至 1–16 个槽位；每轮结束后自动保存证据并核验复位。": "Starts with Slot 1 and scales up to 1–16 slots; evidence is saved and slots reset automatically.",
  "异常槽位安全保护": "Stale Slot Protection", "异常中断的槽位可按策略手动复位（Manual）或在旧进程已退出时自动自愈（AutoRecover）；存活进程绝不擅自强杀，仅在确认后可执行强制复位。": "Stale slots follow Manual reset or AutoRecover (when the old process is dead); live processes are never killed without explicit Force Reset.",
  "游戏测试池（槽位管理）": "Game Pool (Slot Management)", "刷新槽位": "Refresh Slots",
  "槽位数量上限（1–16）": "Max Slots (1–16)", "并发运行上限（1–槽位上限）": "Max Concurrency (1–Slots)",
  "异常中断槽位恢复": "Stale Slot Recovery", "手动复位（Manual）": "Manual Reset (Manual)", "自动自愈（AutoRecover）": "Auto Recover (AutoRecover)",
  "保存配置": "Save Pool Config", "高级：池状态与本地恢复记录": "Advanced: Raw Pool Status & Recovery",
  "数据目录就绪": "Storage Ready", "数据目录未就绪": "Storage Not Ready", "已核对当前存储状态": "Storage verified",
  "可用": "Ready", "未初始化": "Uninitialized", "运行中": "Active", "已租用": "Leased", "占用中": "Busy",
  "已完成": "Completed", "失败": "Failed", "已隔离": "Quarantined", "不可用": "Unavailable", "缺失": "Missing",
  "同步基线": "Sync Baseline", "核验复位": "Verify & Reset", "强制复位": "Force Reset", "查看实时进度 →": "Live Progress →",
  "选择配置并管理要加载的 MOD；探针策略与依赖声明位于下方高级设置。": "Pick a profile and manage active mods; probes & prerequisites are under Advanced.",
  "选择配置（Profile）": "Select Profile", "打开配置": "Open", "新建 Profile": "New Profile", "复制当前 Profile": "Duplicate",
  "用于运行参数": "Use in Runs", "高级：指定外部 Profile 目录": "Advanced: External Profile Directory", "打开外部目录": "Open External",
  "MOD 加载顺序": "Mod Load Order", "按 packageId 从上到下加载，也可扫描游戏目录直接添加。": "Loaded top-to-bottom by packageId.",
  "添加": "Add", "扫描并添加已安装 MOD": "Scan Installed & Workshop Mods", "扫描游戏与 Workshop MOD": "Scan Mods",
  "高级：批量编辑 packageId 文本": "Advanced: Bulk Edit packageIds", "应用列表": "Apply List",
  "高级设置：探针策略（ProbePolicies）、无渲染白名单与前置依赖": "Advanced: ProbePolicies, Headless & Prerequisites",
  "检查前置依赖": "Check Prerequisites", "保存配置": "Save Profile",
  "快速自测": "Quick Self-Test", "单轮启动，验证环境是否正常": "Single run to verify setup",
  "运行 XML 计划": "Run XML Plan", "复用常驻游戏进程执行测试步骤": "Reuse warm game session",
  "启动测试": "Start Test", "MOD 配置（Profile）": "Profile", "C# 测试用例": "C# Test Case",
  "XML 计划文件": "XML Plan File", "会话名称": "Session Name", "高级设置": "Advanced Settings",
  "预览命令": "Preview Command", "开始测试": "Start Test", "实时推进与日志": "Live Progress & Logs",
  "当前作业": "Current Job", "取消作业": "Cancel Job", "查看命令行": "View Command Line", "复制": "Copy",
  "运行证据": "Run Evidence", "刷新记录": "Refresh Runs", "运行记录": "Run Record", "证据文件": "Evidence File",
  "读取证据": "Open Evidence", "帧性能对比": "Frame Performance Comparison", "当前结果": "Current Run",
  "参考结果（可选）": "Baseline (Optional)", "查看对比": "Compare", "待命": "Idle", "没有活动作业": "No active jobs",
  "离线编辑 · 直接运行": "Offline Edit · Direct Run",
  "第一步：选择或保存计划": "Step 1: Choose or Save Plan",
  "刷新模板": "Refresh Templates", "模板与已保存计划": "Templates & Saved Plans", "载入模板": "Load Template",
  "新建空白计划": "New Blank Plan", "保存文件名": "File Name", "仅保存计划": "Save Only", "保存并运行 ↗": "Save & Run ↗",
  "第二步（左）：步骤目录": "Step 2 (Left): Step Catalog", "小人": "Pawns", "推进时间": "Ticks", "物品": "Items",
  "断言检查": "Asserts", "建筑": "Buildings", "界面": "UI", "搜索": "Search",
  "第二步（右）：当前计划步骤": "Step 2 (Right): Plan Steps", "+ 手动加步骤": "+ Add Step", "刷新视图": "Sync View",
  "高级设置：查看 / 手工编辑原始 XML 代码与离线校验": "Advanced: Raw XML Editor & Offline Validation", "立即校验": "Validate Now",
  "检测配置": "Diagnostic Setup", "本次运行会创建独立测试副本，不影响原存档。": "Runs in an isolated copy, leaving your original save untouched.",
  "重新扫描存档": "Rescan Saves", "选择存档（.rws）": "Select Save (.rws)", "或手动填写存档路径": "Or enter save path manually",
  "MOD 列表": "Mod List", "读取存档自带 MOD 列表": "Load Save's Mod List", "使用当前 MOD 列表": "Use Active Mod List",
  "全选": "Select All", "仅保留核心": "Core Only", "展开全部": "Expand All", "收起列表": "Collapse",
  "启用 NoWindow 无窗口模式（推荐）": "Enable NoWindow background mode (recommended)",
  "深度定位高消耗 MOD 与组件（推荐）": "Deep profile top mods & methods (recommended)",
  "开始存档性能检测 ↗": "Start Save Profiling ↗", "检测进度与实时状态": "Live Progress & Status",
  "停止本次检测": "Stop Profiling", "性能体检报告": "Performance Report",
  "忽略原版与 DLC 组件": "Hide Vanilla & Official DLCs", "复制 Markdown 报告": "Copy Markdown",
  "历史体检记录": "History Record", "对比参考（可选）": "Compare With (Optional)", "查看 / 对比报告": "View / Compare",
  "槽位已就绪": "Slot Ready", "请先完成环境准备": "Setup Required", "本机操作 · 证据可追溯": "Local · Traceable Evidence",
  "暂无作业": "No jobs", "不对比": "None", "选择一次存档体检记录": "Select a save profiling record",
  "暂无存档体检记录": "No save profiling records yet", "选择一轮运行": "Select a run", "选择运行": "Select run",
  "先选择运行": "Select a run first", "使用结果自带比较": "Use built-in comparison"
};
const originalTextMap = new WeakMap();
const originalAttrMap = new WeakMap();
function tr(text) {
  const s = String(text ?? "");
  if (state.lang !== "en") return s;
  return enDict[s.trim()] ? s.replace(s.trim(), enDict[s.trim()]) : s;
}
function applyLanguageToDom(root = document.body) {
  const isEn = state.lang === "en";
  document.documentElement.lang = isEn ? "en" : "zh-CN";
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  let current;
  while ((current = walker.nextNode())) {
    const parentTag = current.parentElement?.tagName;
    if (parentTag === "SCRIPT" || parentTag === "STYLE" || parentTag === "PRE" || parentTag === "CODE") continue;
    if (!originalTextMap.has(current)) originalTextMap.set(current, current.nodeValue);
    const orig = originalTextMap.get(current);
    const trimmed = orig.trim();
    if (!trimmed) continue;
    if (isEn) {
      if (enDict[trimmed]) current.nodeValue = orig.replace(trimmed, enDict[trimmed]);
    } else if (current.nodeValue !== orig) {
      current.nodeValue = orig;
    }
  }
  const btn = $("lang-toggle");
  if (btn) btn.textContent = isEn ? "🌐 中文" : "🌐 EN";
  const themeBtn = $("theme-toggle");
  if (themeBtn) {
    const light = document.documentElement.dataset.theme === "light";
    themeBtn.textContent = isEn ? (light ? "🌙 Dark" : "☀ Light") : (light ? "🌙 夜间模式" : "☀ 白天模式");
  }
  showPage();
}
function setLanguage(lang) {
  state.lang = lang === "en" ? "en" : "zh";
  try { localStorage.setItem("rath-panel-lang", state.lang); } catch { }
  applyLanguageToDom(document.body);
  if (state.environment) renderPool(state.environment.pool || {});
  if (state.environment) renderOnboardingWizard(state.environment);
  if (state.environment) renderSavePerfPreflight(state.environment);
  renderJobSelector();
  if (state.spCurrentReport) renderSavePerfReportView();
}
function initLanguage() {
  let saved = "zh";
  try { saved = localStorage.getItem("rath-panel-lang") || "zh"; } catch { }
  state.lang = saved === "en" ? "en" : "zh";
  applyLanguageToDom(document.body);
}
const pageNames = { environment: "环境与存储", profiles: "配置与 MOD", runs: "运行与证据", plans: "XML 计划工作台", saveperf: "存档性能检测" };
const statusNames = {
  Ready: "可用", Uninitialized: "未初始化", Active: "运行中", Leased: "已租用", Running: "运行中", Busy: "占用中",
  Completed: "已完成", Failed: "失败", Blocked: "已阻塞", AwaitingSummary: "等待运行摘要", CancelRequested: "已请求取消", FinishedAfterCancelRequest: "取消请求后已结束", MonitorFailed: "监视失败",
  Quarantined: "已隔离", Unavailable: "不可用", Missing: "缺失", SyncPending: "等待同步",
  queued: "等待中", starting: "启动中", running: "运行中", completed: "已完成", succeeded: "已完成",
  failed: "失败", cancelled: "已取消", canceled: "已取消", cancelling: "正在取消", canceling: "正在取消",
  complete: "采集完成", partial: "部分采集", no_samples: "没有样本", unavailable: "不可采集",
  regression_detected: "发现性能回归", no_regression_detected: "未发现性能回归",
  no_regression_in_compared_steps: "已比较步骤未发现回归", insufficient_evidence: "比较证据不足"
};
const kindNames = {
  "external-run": "后台运行", "profile-save": "存档性能检测", "run-tests": "运行测试",
  "single": "单次运行", "warm": "常驻会话", "warm-session": "常驻会话",
  "pool": "槽位维护", "configure-storage": "存储绑定", "prerequisites": "依赖检查"
};

function node(tag, className, text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined && text !== null) element.textContent = String(text);
  return element;
}
function asArray(value) { return Array.isArray(value) ? value : []; }
function json(value) { return JSON.stringify(value, null, 2); }
function value(id) { return $(id).value.trim(); }
function lines(id) { return value(id).split(/\r?\n/).map((line) => line.trim()).filter(Boolean); }
function labelStatus(status) { return tr(statusNames[status] || status || "未知"); }
function notify(message, type = "info") {
  const target = $("global-message");
  target.textContent = message;
  target.className = `notice ${type}`;
  target.hidden = false;
}
function errorMessage(error) { return error instanceof Error ? error.message : String(error); }
function badge(element, text, tone = "neutral") {
  element.textContent = text;
  element.className = `tag ${tone}`;
}
function isTerminal(job) {
  return job.exitCode != null || ["completed", "succeeded", "failed", "blocked", "cancelled", "canceled", "exited", "finishedaftercancelrequest", "monitorfailed"].includes(String(job.status).toLowerCase());
}
function jobTone(job) {
  const status = String(job.status || "").toLowerCase();
  if (status === "failed" || status === "blocked" || (job.exitCode != null && job.exitCode !== 0)) return "danger";
  if (status.includes("cancel")) return "warning";
  return isTerminal(job) ? "" : "neutral";
}
function prettyTime(raw) {
  if (!raw) return "";
  const date = new Date(raw);
  return Number.isNaN(date.getTime()) ? String(raw) : date.toLocaleString("zh-CN", { hour12: false });
}
function option(select, key, label) {
  const item = node("option", "", label);
  item.value = key;
  select.append(item);
}
function fillSelect(select, items, emptyLabel, selected = select.value) {
  select.replaceChildren();
  if (emptyLabel != null) option(select, "", emptyLabel);
  for (const item of items) option(select, item.value, item.label);
  if ([...select.options].some((item) => item.value === selected)) select.value = selected;
}
function detailBlock(title, content, open = false) {
  const details = node("details", "details");
  details.open = open;
  details.append(node("summary", "", title), node("pre", "json-view", typeof content === "string" ? content : json(content)));
  return details;
}
async function api(path, body) {
  if (state.serverStopped) throw new Error("本地控制面板后台服务已停止；如需继续操作，请重新双击 start-panel.bat 启动。");
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 60000);
  try {
    const options = { credentials: "same-origin", signal: controller.signal, cache: "no-store", headers: { Accept: "application/json" } };
    if (body !== undefined) {
      options.method = "POST";
      options.headers["Content-Type"] = "application/json";
      options.headers["X-Panel-Token"] = state.token;
      options.body = JSON.stringify(body);
    }
    const response = await fetch(path, options);
    const text = await response.text();
    let result;
    try { result = text ? JSON.parse(text) : {}; }
    catch { throw new Error(`本地接口返回了无法解析的响应（HTTP ${response.status}）。`); }
    if (!response.ok) throw new Error(result.error || result.message || `请求失败（HTTP ${response.status}）`);
    return result;
  } catch (error) {
    if (error.name === "AbortError") throw new Error("本地接口在 60 秒内未响应；已启动的作业可在运行页继续查看。");
    throw error;
  } finally { clearTimeout(timeout); }
}
async function busy(button, action) {
  if (button?.disabled) return;
  if (button) button.disabled = true;
  try { return await action(); }
  catch (error) { notify(errorMessage(error), "error"); }
  finally {
    if (button && !(button.id === "stop-server" && state.serverStopped)) button.disabled = false;
    if (button?.id === "job-cancel") renderSelectedJob();
  }
}
function bind(id, event, action) {
  $(id).addEventListener(event, (eventObject) => {
    if (event === "submit") eventObject.preventDefault();
    const button = event === "submit" ? $(id).querySelector('button[type="submit"]') : $(id);
    void busy(button, () => action(eventObject));
  });
}

function showPage() {
  const name = location.hash.slice(1);
  const current = pageNames[name] ? name : "environment";
  for (const page of Object.keys(pageNames)) $("page-" + page).hidden = current !== page;
  for (const link of document.querySelectorAll(".nav-link")) {
    const active = link.dataset.page === current;
    link.classList.toggle("active", active);
    if (active) link.setAttribute("aria-current", "page"); else link.removeAttribute("aria-current");
  }
  $("current-page-label").textContent = tr(pageNames[current]);
  document.title = `${tr(pageNames[current])} · RimWorld Harness`;
}

async function refreshEnvironment() {
  const game = value("rimworld-path");
  const result = await api("/api/environment" + (game ? `?rimWorldPath=${encodeURIComponent(game)}` : ""));
  state.environment = result;
  const storage = result.storage || {};
  const pool = result.pool || {};
  const runtimeMode = result.runtimeMode || storage.runtimeMode || { executionMode: "Standard" };
  const isLightweight = runtimeMode.executionMode === "Lightweight";
  const root = storage.boundDataRoot || storage.dataRoot || "尚未配置";
  $("metric-data-root").textContent = root;
  if ($("execution-mode")) $("execution-mode").value = isLightweight ? "Lightweight" : "Standard";
  if (storage.boundDataRoot || storage.dataRoot) $("data-root").value = root;
  if (!value("rimworld-path")) $("rimworld-path").value = result.rimWorldPath || storage.rimWorldPath || state.session.rimWorldPath || "";
  const online = storage.online === true;
  badge($("storage-badge"), isLightweight ? (online ? "轻量直连就绪" : "轻量目录不可用") : (online ? "数据目录就绪" : "数据目录未就绪"), online ? "" : "warning");
  $("metric-storage-note").textContent = isLightweight
    ? (online ? `轻量直连 · 滚动保留最近 ${runtimeMode.maxRetainedRuns || 10} 轮` : (storage.reason || "轻量数据目录不可用"))
    : (online ? "已核对当前存储状态" : storage.reason || "请先在下方绑定一个专用测试数据目录");
  $("storage-warning").hidden = online;
  $("storage-warning").textContent = storage.reason || "请先在下方绑定一个专用测试数据目录";
  $("environment-details").textContent = json(result);
  const checks = $("environment-checks");
  checks.replaceChildren();
  for (const [text, available] of [
    [isLightweight ? "模式：轻量直连" : "模式：标准槽位池", true],
    [`RimWorld ${storage.rimWorldVersion || "未识别"}`, Boolean(storage.rimWorldVersion)],
    ["Harmony " + (storage.harmonyAvailable ? "可用" : "未找到"), storage.harmonyAvailable],
    ["Controller " + (result.controllerAvailable ? "已构建" : "待构建"), result.controllerAvailable]
  ]) {
    const item = node("span");
    badge(item, text, available ? "neutral" : "warning");
    checks.append(item);
  }
  renderPool(pool);
  renderLightweightPoolState(isLightweight, runtimeMode);
  renderOnboardingWizard(result);
  renderSavePerfPreflight(result);
  $("connection-light").className = "status-light connected";
  $("connection-label").textContent = "本地服务已连接";
}
function renderLightweightPoolState(isLightweight, runtimeMode) {
  const notice = $("lightweight-pool-notice");
  if (!notice) return;
  notice.hidden = !isLightweight;
  $("pool-config-card").hidden = isLightweight;
  $("pool-slots").hidden = isLightweight;
  if (isLightweight) {
    const activeText = runtimeMode.lightweightActive
      ? `当前运行中（RunId: ${runtimeMode.lightweightActiveRunId || "未知"}）`
      : "主盘直连空闲";
    notice.textContent = `当前为轻量直连模式（${activeText}）：直接使用主盘 RimWorld 且 MOD 全走目录联接，无需同步游戏池槽位。测试期间请避免让 Steam 更新游戏；若常驻会话运行中需重编译待测 MOD，请先停止会话。`;
    $("metric-ready").innerHTML = `轻量 <small>直连</small>`;
    $("metric-concurrency").innerHTML = `1 <small>单进程锁</small>`;
  }
}
function renderOnboardingWizard(env) {
  const storage = env?.storage || {};
  const runtimeMode = env?.runtimeMode || storage.runtimeMode || { executionMode: "Standard" };
  const isLightweight = runtimeMode.executionMode === "Lightweight";
  const slots = asArray(env?.pool?.Slots);
  const gameOk = Boolean(storage.rimWorldVersion);
  const storageOk = storage.online === true;
  const slotOk = isLightweight ? true : slots.some((slot) => slot.Status === "Ready");
  const mark = (id, noteId, ok, okText, todoText) => {
    const el = $(id);
    el.className = `wizard-step ${ok ? "done" : "pending"}`;
    $(noteId).textContent = ok ? okText : todoText;
  };
  mark("wizard-step-game", "wizard-game-note", gameOk, `已识别 RimWorld ${storage.rimWorldVersion}`, "点击下方「自动探测」，或手动填写 Steam 游戏目录");
  mark("wizard-step-storage", "wizard-storage-note", storageOk, `已绑定 ${storage.boundDataRoot || storage.dataRoot}`, storage.reason || "输入专用空目录后点击「绑定目录」");
  mark("wizard-step-slot", "wizard-slot-note", slotOk, isLightweight ? "轻量模式直连主盘，无需同步槽位" : "已有可用槽位，可直接开始测试", "在下方槽位 01 点击「同步基线」");
  const readyAll = gameOk && storageOk && slotOk;
  $("wizard-summary").textContent = tr(readyAll ? "环境已就绪，点击右侧按钮即可运行首次自测。" : "请先完成下方标注的步骤。");
  $("wizard-selftest").disabled = !readyAll;
  if ($("wizard-auto-slot")) $("wizard-auto-slot").hidden = isLightweight;
}
async function loadPreferences() {
  try {
    const pref = await api("/api/preferences");
    if (pref.rimWorldPath && !value("rimworld-path")) $("rimworld-path").value = pref.rimWorldPath;
    if (pref.workshopPath && !value("workshop-path")) $("workshop-path").value = pref.workshopPath;
    syncWorkshopInputs();
  } catch { }
}
function syncWorkshopInputs() {
  const ws = value("workshop-path");
  if (ws && !value("run-workshop")) $("run-workshop").value = ws;
  if (ws && !value("scan-workshop")) $("scan-workshop").value = ws;
}
async function savePreferences(silent = false) {
  const rimWorldPath = value("rimworld-path");
  const workshopPath = value("workshop-path");
  if (!rimWorldPath && !workshopPath) return;
  const saved = await api("/api/preferences", { rimWorldPath, workshopPath });
  if (saved.rimWorldPath) $("rimworld-path").value = saved.rimWorldPath;
  if (saved.workshopPath) $("workshop-path").value = saved.workshopPath;
  syncWorkshopInputs();
  if (!silent) notify("已记住 RimWorld 与创意工坊路径，下次打开面板会自动填入。", "");
}
async function detectRimWorld() {
  const result = await api("/api/environment/detect");
  const installs = asArray(result.installs);
  if (!installs.length) throw new Error("未在常见 Steam 目录探测到 RimWorld，请手动填写安装目录。");
  $("rimworld-path").value = installs[0].path;
  if (installs[0].workshopPath) $("workshop-path").value = installs[0].workshopPath;
  await savePreferences(true);
  notify(`已自动探测并保存 RimWorld（${installs[0].version}）${installs[0].workshopPath ? " 与创意工坊目录" : ""}。`, "");
  await refreshEnvironment();
}
async function applyExecutionMode() {
  const mode = value("execution-mode") || "Standard";
  const rimWorldPath = value("rimworld-path");
  const payload = { kind: "configure-mode", mode };
  if (rimWorldPath) payload.rimWorldPath = rimWorldPath;
  await startCommand(payload, { silentPage: true });
}
async function autoSetupSlotFromGamePath() {
  if (!value("rimworld-path")) await detectRimWorld();
  const game = value("rimworld-path");
  if (!game) throw new Error("未找到 RimWorld 安装目录，请先手动填写。");
  await savePreferences(true);
  if (state.environment?.storage?.online !== true) {
    scrollAndFlash($("env-config-card"), $("data-root"));
    throw new Error("请先在上方填写一个空目录并点击「绑定目录」，再自动配置槽位。");
  }
  const slots = asArray(state.environment?.pool?.Slots);
  const targetIdx = slots.findIndex((s) => s.Status === "Uninitialized");
  const slotNumber = targetIdx >= 0 ? targetIdx + 1 : 1;
  notify(`正在从 ${game} 自动同步槽位 0${slotNumber}…`, "info");
  await startCommand({ kind: "pool", action: "Sync", slotNumber, rimWorldPath: game });
}
async function bindStorageDirectory() {
  const dataRoot = value("data-root");
  if (!dataRoot) throw new Error("请先输入要绑定的专用测试数据目录（例如 C:\\RimWorld-AutoTest-Data）。");
  await startCommand({ kind: "configure-storage", dataRoot });
}
function scrollAndFlash(cardEl, focusEl) {
  if (!cardEl) return;
  cardEl.scrollIntoView({ behavior: "smooth", block: "center" });
  cardEl.classList.remove("flash-highlight");
  void cardEl.offsetWidth;
  cardEl.classList.add("flash-highlight");
  window.setTimeout(() => cardEl.classList.remove("flash-highlight"), 1400);
  if (focusEl && typeof focusEl.focus === "function") {
    window.setTimeout(() => focusEl.focus({ preventScroll: true }), 320);
  }
}
function renderPool(pool) {
  const slots = asArray(pool.Slots);
  const capacity = Number(pool.Capacity) >= 1 ? Number(pool.Capacity) : Math.max(1, slots.length);
  const concurrency = Number(pool.TrialConcurrencyLimit) >= 1 ? Number(pool.TrialConcurrencyLimit) : 1;
  const ready = slots.filter((slot) => slot.Status === "Ready").length;
  $("metric-ready").replaceChildren(document.createTextNode(String(ready) + " "), node("small", "", `/ ${capacity}`));
  $("metric-concurrency").replaceChildren(document.createTextNode(String(concurrency) + " "), node("small", "", "个任务"));
  $("pool-slot-count").value = String(capacity);
  $("pool-max-concurrency").value = String(concurrency);
  $("pool-max-concurrency").max = String(capacity);
  if ($("pool-stale-recovery")) $("pool-stale-recovery").value = pool.StaleSlotRecovery === "AutoRecover" ? "AutoRecover" : "Manual";
  $("pool-config-save").disabled = pool.StorageStatus === "Unavailable";
  $("pool-root").textContent = pool.Root || "池路径不可用";
  $("pool-details").textContent = json(pool);
  const container = $("pool-slots");
  container.replaceChildren();
  for (let index = 0; index < capacity; index++) {
    const slot = slots[index] || { Status: pool.StorageStatus === "Unavailable" ? "Unavailable" : "Uninitialized" };
    const card = node("article", "slot-card");
    const heading = node("div", "slot-heading");
    const title = node("h3");
    const slotLabel = String(index + 1).padStart(2, "0");
    title.append(node("span", "slot-symbol", "▤"), document.createTextNode(`槽位 ${slotLabel}`));
    const tag = node("span");
    badge(tag, labelStatus(slot.Status), slot.Status === "Ready" ? "" : ["Uninitialized", "Active", "Leased", "Running"].includes(slot.Status) ? "neutral" : "warning");
    heading.append(title, tag);
    const facts = node("dl", "slot-facts");
    for (const [name, content] of [["版本", slot.Version], ["Build ID", slot.BuildId], ["Run ID", slot.RunId], ["游戏 PID", slot.GamePid], ["状态说明", slot.Reason]]) {
      if (content == null && (name === "游戏 PID" || name === "状态说明")) continue;
      facts.append(node("dt", "", name), node("dd", "", content || "—"));
    }
    const actions = node("div", "button-row");
    if (slot.RunId && ["Active", "Leased", "Running"].includes(slot.Status)) {
      const watchBtn = node("button", "button primary small", "查看实时进度 →");
      watchBtn.type = "button";
      watchBtn.addEventListener("click", () => void busy(watchBtn, async () => {
        await refreshJobs();
        const match = [...state.jobs.values()].find((j) => j.runId === slot.RunId || (j.id || j.jobId) === `external:${slot.RunId}`);
        if (match) {
          state.selectedJob = match.id || match.jobId;
          renderJobSelector();
          await pollJob(state.selectedJob);
        }
        location.hash = "runs";
      }));
      actions.append(watchBtn);
    }
    for (const [action, text] of [["Sync", "同步基线"], ["Reset", "核验复位"]]) {
      const button = node("button", "button secondary small", text);
      button.type = "button";
      button.disabled = pool.StorageStatus === "Unavailable";
      button.addEventListener("click", () => void busy(button, () => startCommand({ kind: "pool", action, slotNumber: index + 1, rimWorldPath: value("rimworld-path") })));
      actions.append(button);
    }
    if (slot.RunId && !["Ready", "Uninitialized"].includes(slot.Status)) {
      const forceBtn = node("button", "button subtle danger-text small", "强制复位");
      forceBtn.type = "button";
      forceBtn.disabled = pool.StorageStatus === "Unavailable";
      forceBtn.addEventListener("click", () => void busy(forceBtn, async () => {
        const label = slot.RunId ? `（运行 ${slot.RunId}）` : "";
        if (!window.confirm(`确认强制复位槽位 ${slotLabel}${label}？若存在关联游戏进程将被直接终止。`)) return;
        await startCommand({ kind: "pool", action: "Reset", slotNumber: index + 1, rimWorldPath: value("rimworld-path"), force: true, expectedRunId: slot.RunId });
      }));
      actions.append(forceBtn);
    }
    card.append(heading, facts, actions);
    container.append(card);
  }
  if (state.lang === "en") applyLanguageToDom(container);
}

async function refreshProfiles() {
  const result = await api("/api/profiles");
  state.profiles = asArray(result.profiles);
  fillSelect($("profile-select"), state.profiles.map((profile) => ({ value: profile.path, label: profile.name })), "选择仓库 Profile");
  $("profile-names").replaceChildren();
  for (const profile of state.profiles) option($("profile-names"), profile.name, profile.name);
}
function markDirty() {
  state.dirty = true;
  badge($("profile-state"), "有未保存更改", "warning");
  $("profile-edit-note").textContent = "更改尚未写入 Profile。";
}
function profileCanChange() {
  return !state.dirty || window.confirm("当前 Profile 有未保存更改。放弃这些更改并打开其他配置？");
}
function loadProfile(profile) {
  state.profile = profile;
  state.mods = [...asArray(profile.activeMods)];
  state.originalMods = [...state.mods];
  state.files = new Map(asArray(profile.files).map((file) => [file.file, file.content || ""]));
  state.originalFiles = new Map(state.files);
  state.dirty = false;
  state.probeFile = "";
  $("headless-content").value = state.files.get("HeadlessProbePolicies.json") || "";
  $("prerequisites-content").value = state.files.get("Prerequisites.json") || "";
  $("profile-location").textContent = profile.path;
  $("profile-edit-note").textContent = asArray(profile.warnings).join("；") || "已载入。保存会更新此目录中的配置文件。";
  $("profile-save").disabled = false;
  $("profile-preflight").disabled = false;
  badge($("profile-state"), profile.name || "已载入", "neutral");
  renderMods();
  renderProbeFiles();
}
async function openProfile(path) {
  if (!path) throw new Error("请选择 Profile 或输入外部 Profile 目录。");
  $("page-profiles").inert = true;
  try { loadProfile(await api("/api/profile/open", { path })); }
  finally { $("page-profiles").inert = false; }
}
function renderMods() {
  const list = $("mod-list");
  list.replaceChildren();
  $("mod-count").textContent = String(state.mods.length);
  $("mod-bulk").value = state.mods.join("\n");
  if (!state.mods.length) list.append(node("li", "empty-state", state.profile ? "尚未添加 MOD。" : "打开 Profile 后查看 MOD 列表。"));
  state.mods.forEach((packageId, index) => {
    const row = node("li", "mod-item");
    row.append(node("span", "mod-index", String(index + 1).padStart(2, "0")), node("span", "mod-name", packageId));
    const controls = node("div", "mod-controls");
    for (const [label, symbol, disabled, action] of [
      ["上移", "↑", index === 0, () => { [state.mods[index - 1], state.mods[index]] = [state.mods[index], state.mods[index - 1]]; }],
      ["下移", "↓", index === state.mods.length - 1, () => { [state.mods[index + 1], state.mods[index]] = [state.mods[index], state.mods[index + 1]]; }],
      ["移除", "×", false, () => { state.mods.splice(index, 1); }]
    ]) {
      const button = node("button", "icon-button", symbol);
      button.type = "button";
      button.title = `${label} ${packageId}`;
      button.setAttribute("aria-label", button.title);
      button.disabled = disabled;
      button.addEventListener("click", () => { action(); markDirty(); renderMods(); });
      controls.append(button);
    }
    row.append(controls);
    list.append(row);
  });
}
function addMod(packageId) {
  if (!state.profile) throw new Error("请先打开一个 Profile。");
  if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,255}$/.test(packageId)) throw new Error("packageId 应为最多 256 位的英文字母、数字、点、连字符或下划线，并以字母或数字开头。");
  if (state.mods.some((id) => id.toLowerCase() === packageId.toLowerCase())) throw new Error(`列表中已有 ${packageId}。`);
  state.mods.push(packageId);
  markDirty();
  renderMods();
}
function captureProbe() {
  if (state.probeFile) state.files.set(state.probeFile, $("probe-content").value);
}
function renderProbeFiles(preferred = state.probeFile) {
  const files = [...state.files.keys()].filter((file) => file.startsWith("ProbePolicies/")).sort();
  fillSelect($("probe-file-select"), files.map((file) => ({ value: file, label: file.slice("ProbePolicies/".length) })), files.length ? null : "暂无策略文件", preferred);
  state.probeFile = $("probe-file-select").value;
  $("probe-content").value = state.files.get(state.probeFile) || "";
  $("probe-content").disabled = !state.probeFile;
  $("probe-remove").disabled = !state.probeFile;
}
function validateProfileDraft() {
  captureProbe();
  for (const [file, id] of [["HeadlessProbePolicies.json", "headless-content"], ["Prerequisites.json", "prerequisites-content"]]) {
    const content = $(id).value;
    if (content.trim()) {
      try { JSON.parse(content); } catch (error) { throw new Error(`${file} 的 JSON 无效：${errorMessage(error)}`); }
      state.files.set(file, content);
    } else state.files.delete(file);
  }
  for (const [file, content] of state.files) {
    if (!file.startsWith("ProbePolicies/")) continue;
    const document = new DOMParser().parseFromString(content, "application/xml");
    if (document.getElementsByTagName("parsererror").length) throw new Error(`${file} 的 XML 格式无效。`);
  }
}
async function saveProfile() {
  if (!state.profile) throw new Error("请先打开一个 Profile。");
  validateProfileDraft();
  const path = state.profile.path;
  let savedCount = 0;
  $("page-profiles").inert = true;
  try {
    if (json(state.mods) !== json(state.originalMods)) {
      await api("/api/profile/mods", { path, activeMods: state.mods });
      state.originalMods = [...state.mods];
      savedCount++;
    }
    // 先落地被引用的策略，再保存声明，最后移除旧策略。
    const rank = (file) => file.startsWith("ProbePolicies/") ? (state.files.has(file) ? 0 : 2) : 1;
    const pendingFiles = [...new Set([...state.originalFiles.keys(), ...state.files.keys()])].sort((a, b) => rank(a) - rank(b));
    for (const file of pendingFiles) {
      const content = state.files.has(file) ? state.files.get(file) : null;
      if (content === (state.originalFiles.has(file) ? state.originalFiles.get(file) : null)) continue;
      await api("/api/profile/file", { path, file, content });
      if (content === null) state.originalFiles.delete(file); else state.originalFiles.set(file, content);
      savedCount++;
    }
    state.dirty = false;
    badge($("profile-state"), "已保存", "");
    $("profile-edit-note").textContent = "配置已保存到当前 Profile。";
    notify(savedCount ? `Profile 已保存（${savedCount} 项更改）。` : "Profile 没有需要保存的更改。", "");
  } catch (error) {
    if (savedCount) throw new Error(`已保存 ${savedCount} 项，其余更改仍保留在编辑器：${errorMessage(error)}`);
    throw error;
  } finally { $("page-profiles").inert = false; }
}
async function askText(title, label, initial) {
  $("text-dialog-title").textContent = title;
  $("text-dialog-label").firstChild.textContent = label;
  $("text-dialog-input").value = initial;
  const dialog = $("text-dialog");
  dialog.returnValue = "";
  dialog.showModal();
  $("text-dialog-input").focus();
  return await new Promise((resolve) => {
    dialog.addEventListener("close", () => resolve(dialog.returnValue === "confirm" ? value("text-dialog-input") : null), { once: true });
  });
}
async function createProfile(copy) {
  if (copy && !state.profile) throw new Error("请先打开需要复制的 Profile。");
  if (state.dirty) throw new Error("请先保存当前 Profile，再创建或复制配置。");
  const path = await askText(copy ? "复制当前 Profile" : "新建 Profile", "新 Profile 目录", `${state.session.repoRoot}\\profiles\\`);
  if (!path) return;
  const request = { path };
  if (copy) request.sourcePath = state.profile.path;
  $("page-profiles").inert = true;
  try {
    loadProfile(await api("/api/profile/create", request));
    $("profile-path").value = path;
    await refreshProfiles();
    notify(copy ? "Profile 已复制。" : "Profile 已创建。", "");
  } finally { $("page-profiles").inert = false; }
}
async function scanMods() {
  const result = await api("/api/mods/scan", { rimWorldPath: value("rimworld-path"), modSources: lines("scan-mod-sources"), workshopPath: value("scan-workshop") });
  const target = $("scan-results");
  target.replaceChildren();
  target.append(node("p", "help", `找到 ${asArray(result.mods).length} 个 MOD。`));
  for (const mod of asArray(result.mods)) {
    const row = node("div", "scan-item");
    const description = node("div");
    description.append(node("strong", "", mod.name || mod.packageId), node("p", "", mod.packageId), node("p", "", mod.path));
    if (asArray(mod.dependencies).length) description.append(node("p", "", `依赖：${mod.dependencies.map((item) => typeof item === "string" ? item : item.packageId || item.name || json(item)).join("、")}`));
    const button = node("button", "button subtle small", "添加");
    button.type = "button";
    button.addEventListener("click", () => void busy(button, () => { addMod(mod.packageId); }));
    row.append(description, button);
    target.append(row);
  }
  if (asArray(result.errors).length) target.append(detailBlock("扫描时遇到的问题", result.errors, true));
}

function runRequest() {
  const warm = value("run-kind") === "warm-session";
  const passive = warm && ["status", "stop"].includes(value("warm-command"));
  const request = {
    kind: warm ? "warm" : "single", rimWorldPath: value("rimworld-path"),
    environmentProfile: value("run-environment"), buildHarness: $("run-build").checked
  };
  if (!passive && value("run-profile-path")) request.profilePath = value("run-profile-path");
  else if (!passive && value("run-profile")) {
    const selected = state.profiles.find((profile) => profile.name.toLowerCase() === value("run-profile").toLowerCase());
    if (!selected) throw new Error("未找到此仓库 Profile；可在外部 Profile 目录中填写完整路径。");
    request.profilePath = selected.path;
  }
  for (const [key, id] of [["launchMode", "run-launch-mode"], ["presetFile", "run-preset"], ["workshopPath", "run-workshop"]]) {
    if (value(id)) request[key] = value(id);
  }
  if (lines("run-mod-source").length) request.modSources = lines("run-mod-source");
  if (warm) {
    request.command = value("warm-command");
    request.sessionName = value("run-session");
    if (value("run-plan")) request.plan = value("run-plan");
    if (lines("run-tracked-path").length) request.trackedPaths = lines("run-tracked-path");
    request.forceRestart = $("run-force-restart").checked;
  } else {
    request.case = value("run-case");
    request.all = $("run-all").checked;
    request.noAutoExit = $("run-no-exit").checked;
    request.noDeploy = $("run-no-deploy").checked;
    for (const [key, id] of [["startupTimeoutSeconds", "run-startup-timeout"], ["runTimeoutSeconds", "run-timeout"], ["noProgressTimeoutSeconds", "run-no-progress"], ["poolWaitSeconds", "run-pool-wait"]]) request[key] = Number(value(id));
  }
  return request;
}
function updateRunKind() {
  const warm = value("run-kind") === "warm-session";
  for (const id of ["warm-command-label", "warm-fields", "tracked-path-label", "run-force-restart-label"]) $(id).hidden = !warm;
  for (const id of ["case-label", "run-timeouts", "run-all-label", "run-no-exit-label", "run-no-deploy-label"]) $(id).hidden = warm;
  $("run-case").disabled = warm || $("run-all").checked;
  const activeMode = warm ? "xml" : "selftest";
  for (const btn of document.querySelectorAll("[data-quick-mode]")) btn.classList.toggle("active", btn.dataset.quickMode === activeMode);
}
function applyQuickMode(mode) {
  if (mode === "selftest") {
    $("run-kind").value = "run-tests";
    if (!value("run-case")) $("run-case").value = "Harness.SelfTest.Basic";
    if (!value("run-profile") && !value("run-profile-path")) $("run-profile").value = "default";
  } else if (mode === "xml") {
    $("run-kind").value = "warm-session";
    $("warm-command").value = "run";
    $("run-environment").value = "LeanLocal";
    if (!value("run-profile") && !value("run-profile-path")) $("run-profile").value = "default";
  }
  updateRunKind();
}
async function previewCommand(request) {
  const result = await api("/api/command/preview", request);
  state.command = result.command || json(result);
  $("command-preview").textContent = state.command;
  return result;
}
async function startCommand(request, tool = null) {
  const preview = request.xml !== undefined ? {} : await previewCommand(request);
  const result = await api("/api/command/start", request);
  const id = result.jobId || result.id;
  if (!id) throw new Error("启动接口未返回作业编号。");
  state.jobs.set(id, { ...result, id, startedAt: new Date().toISOString(), kind: request.kind, command: result.command || preview.command, status: result.status || "running" });
  if (!tool?.inline || !state.selectedJob) state.selectedJob = id;
  // 仅工作台工具任务（具备 kind 字段）注册到 toolJobs，避免 silentPage 等选项误触发工作台结果区渲染。
  if (tool && tool.kind) state.toolJobs.set(id, tool);
  renderJobSelector();
  if (!tool) location.hash = "runs";
  if (!tool?.inline) notify(`作业已启动：${id}`, "");
  await pollJob(id);
  schedulePoll();
  return id;
}
function renderJobSelector() {
  const jobs = [...state.jobs.values()].sort((a, b) => {
    const aActive = !isTerminal(a) ? 0 : 1;
    const bActive = !isTerminal(b) ? 0 : 1;
    if (aActive !== bActive) return aActive - bActive;
    return String(b.startedAt || "").localeCompare(String(a.startedAt || ""));
  });
  fillSelect($("job-select"), jobs.map((job) => ({ value: job.id || job.jobId, label: `${labelStatus(job.status)} · ${kindNames[job.kind] || job.kind || "作业"} · ${job.runId || job.id || job.jobId}` })), jobs.length ? null : "暂无作业", state.selectedJob);
  if ((!state.selectedJob || !state.jobs.has(state.selectedJob)) && jobs.length) state.selectedJob = $("job-select").value;
  const active = jobs.filter((job) => !isTerminal(job)).length;
  badge($("job-count"), active ? `${active} 个活动作业` : "没有活动作业", active ? "" : "neutral");
  renderSelectedJob();
}
function renderSelectedJob() {
  const job = state.jobs.get(state.selectedJob);
  if (!job) return;
  const log = state.logs.get(state.selectedJob);
  badge($("job-status"), labelStatus(job.status), jobTone(job));
  $("job-meta").textContent = [job.id || job.jobId, job.exitCode != null ? `退出码 ${job.exitCode}` : "", prettyTime(job.startedAt || job.startedAtUtc)].filter(Boolean).join(" · ");
  $("job-cancel").disabled = job.canCancel === false || isTerminal(job) || String(job.status).toLowerCase().includes("cancel");
  if (job.command) { state.command = job.command; $("command-preview").textContent = job.command; }
  const output = $("job-log");
  const follow = output.scrollHeight - output.scrollTop - output.clientHeight < 65;
  output.textContent = log?.lines.length ? log.lines.map((line) => `${line.stream === "stderr" ? "[stderr] " : ""}${line.text}`).join("\n") : "等待作业输出…";
  if (follow) output.scrollTop = output.scrollHeight;
  $("job-hint").textContent = job.warning || job.cancelMessage || job.error || (job.canCancel === false && !isTerminal(job) ? "此维护或离线工具命令等待正常结束，不提供进程强制终止。" : "取消将请求停止所选作业；游戏池的复位和恢复由启动器处理。");
  renderLiveProgress(job);
  if (state.spJobId && (job.id || job.jobId) === state.spJobId) renderSavePerfJobStatus(job, log);
}
function renderLiveProgress(job) {
  const box = $("live-progress-box");
  const live = job?.liveProgress;
  const isRunJob = ["single", "warm", "profile-save", "external-run"].includes(job?.kind);
  if (!live && !isRunJob) { box.hidden = true; return; }
  box.hidden = false;
  const strip = $("live-stage-strip");
  strip.replaceChildren();
  const ls = live?.launchStages || {};
  const rs = live?.runState || {};
  const pp = live?.planProgress || {};
  const proven = new Set(asArray(ls.stages).filter((s) => s.status === "proven").map((s) => s.stage || s.name));
  const blocked = ls.blockedAt || "";
  const milestones = [
    { key: "inputs", label: "① 准备输入", done: proven.has("inputsPrepared") || proven.has("gameProcess") || Boolean(rs.state) },
    { key: "pool", label: "② 领取槽位", done: proven.has("poolAdmission") || proven.has("gameProcess") || Boolean(rs.state) },
    { key: "boot", label: "③ 启动游戏", done: proven.has("gameReady") || rs.state === "GAME_READY" || rs.state === "COMPLETED" || Boolean(pp.status) },
    { key: "exec", label: "④ 执行测试", done: rs.state === "COMPLETED" || pp.status === "completed" || (isTerminal(job) && job.exitCode === 0) },
    { key: "verify", label: "⑤ 收集证据", done: proven.has("completionValidation") || isTerminal(job) },
    { key: "reset", label: "⑥ 复位槽位", done: ls.poolReset?.status === "ready" || (isTerminal(job) && job.exitCode === 0) }
  ];
  let activeAssigned = false;
  for (const item of milestones) {
    let cls = "stage-pill";
    if (blocked && !item.done && !activeAssigned) { cls += " blocked"; activeAssigned = true; }
    else if (item.done) cls += " done";
    else if (!isTerminal(job) && !activeAssigned) { cls += " active"; activeAssigned = true; }
    strip.append(node("div", cls, item.label));
  }
  const telBox = $("live-telemetry-strip");
  telBox.replaceChildren();
  const tel = live?.telemetry;
  const telParts = [];
  if (ls.gamePid) telParts.push(`游戏 PID：${ls.gamePid}`);
  if (rs.caseId) telParts.push(`当前用例：${rs.caseId}`);
  else if (pp.currentCaseId) telParts.push(`当前用例：${pp.currentCaseId}`);
  if (tel?.ticksGame != null) telParts.push(`游戏 Tick：${tel.ticksGame}`);
  if (tel?.paused != null) telParts.push(tel.paused ? "状态：已暂停" : "状态：运行中");
  if (tel?.workingSetMb != null) telParts.push(`内存：${numeric(tel.workingSetMb, 0)} MB`);
  if (ls.cause) telParts.push(`阻塞原因：${ls.cause}`);
  telBox.hidden = telParts.length === 0;
  for (const text of telParts) telBox.append(node("span", "", text));

  const stepWrap = $("live-step-wrap");
  const stepList = $("live-step-list");
  stepList.replaceChildren();
  const steps = asArray(pp.steps);
  stepWrap.hidden = steps.length === 0;
  if (steps.length) {
    const doneCount = steps.filter((s) => !["pending", "running"].includes(String(s.status).toLowerCase())).length;
    $("live-step-title").textContent = pp.currentCaseId ? `XML 步骤推进 · ${pp.currentCaseId}` : "XML 步骤推进";
    $("live-step-counter").textContent = `${doneCount} / ${steps.length}`;
    for (const s of steps) {
      const st = String(s.status || "pending").toLowerCase();
      const icon = st === "running" ? "🔄" : st === "pass" ? "✅" : st === "skipped" ? "⏭" : st === "pending" ? "⏳" : "❌";
      const cls = st === "running" ? "running" : st === "pass" ? "pass" : (st === "fail" || st === "error") ? "fail" : "";
      const row = node("li", `live-step-item ${cls}`);
      row.append(node("span", "mono", `${icon} [${s.phase} #${s.index}] ${s.element}`), node("span", "muted", s.message || st));
      stepList.append(row);
    }
  }
}
async function refreshJobs() {
  const result = await api("/api/jobs");
  const incomingIds = new Set();
  for (const job of asArray(result.jobs)) {
    const id = job.id || job.jobId;
    incomingIds.add(id);
    state.jobs.set(id, { ...state.jobs.get(id), ...job, id });
  }
  const activeJob = [...state.jobs.values()].find((j) => !isTerminal(j));
  if (activeJob) {
    const activeId = activeJob.id || activeJob.jobId;
    if (!state.selectedJob || isTerminal(state.jobs.get(state.selectedJob) || {})) state.selectedJob = activeId;
    if (!state.spJobId && (activeJob.kind === "external-run" || activeJob.kind === "profile-save")) state.spJobId = activeId;
  }
  renderJobSelector();
  if (state.selectedJob) await pollJob(state.selectedJob);
  if (state.spJobId && state.spJobId !== state.selectedJob) await pollJob(state.spJobId);
  schedulePoll();
}
async function pollJob(id) {
  if (state.inFlightPolls.has(id)) return state.inFlightPolls.get(id);
  const task = (async () => {
    const log = state.logs.get(id) || { after: 0, lines: [] };
    state.logs.set(id, log);
    const prior = state.jobs.get(id);
    let result;
    // 有界追完分页，避免命令恰好退出时遗漏最后一页日志。
    for (let page = 0; page < 5; page++) {
      result = await api(`/api/job?id=${encodeURIComponent(id)}&after=${log.after}`);
      if (result.logGeneration && result.logGeneration !== log.generation) {
        const restart = log.after > 0;
        log.generation = result.logGeneration;
        if (restart) {
          log.after = 0;
          log.lines = [];
          result.hasMoreLogs = true;
          continue;
        }
      }
      const incoming = asArray(result.lines);
      const lastSequence = log.after;
      for (const line of incoming) {
        if (line.sequence <= log.after) continue;
        log.lines.push(line);
        log.after = line.sequence;
      }
      if (!(result.hasMoreLogs ?? incoming.length === 1000) || log.after === lastSequence) break;
    }
    let characters = log.lines.reduce((count, line) => count + line.text.length, 0);
    while (log.lines.length > 4096 || characters > 1024 * 1024) characters -= log.lines.shift().text.length;
    state.jobs.set(id, { ...prior, ...result, id });
    renderJobSelector();
    if (isTerminal(result) && state.toolJobs.has(id)) {
      const tool = state.toolJobs.get(id);
      finishToolJob(id, result, tool);
      state.toolJobs.delete(id);
      if (tool.kind === "validate" && state.validationPending) scheduleValidation();
    }
    if (isTerminal(result) && prior && !isTerminal(prior) && !["find-step", "validate"].includes(prior.kind)) {
      void Promise.allSettled([refreshEnvironment(), refreshRuns()]).then(async (updates) => {
        const errors = updates.filter((update) => update.status === "rejected").map((update) => errorMessage(update.reason));
        if (errors.length) notify("作业已结束，刷新状态时遇到问题：" + errors.join("；"), "warning");
        if (id === state.spJobId && result.status === "Completed" && result.exitCode === 0) {
          const completedRunId = result.runId || result.runDirectory?.split(/[\\/]/).pop();
          if (state.savePerfRunIds.has(completedRunId)) {
            $("sp-history-select").value = completedRunId;
            try { await loadSavePerfReport(); } catch { }
          }
        }
      });
    }
  })().finally(() => { state.inFlightPolls.delete(id); });
  state.inFlightPolls.set(id, task);
  return task;
}
function shouldPollJob(job) {
  return !isTerminal(job) || job.hasMoreLogs === true;
}
function schedulePoll() {
  clearTimeout(state.pollTimer);
  const active = [...state.jobs.values()].some(shouldPollJob);
  if (!active && !state.toolJobs.size) return;
  state.pollTimer = setTimeout(() => void pollActiveJobs(), document.hidden ? 4000 : 1200);
}
async function pollActiveJobs() {
  if (state.polling) return;
  state.polling = true;
  try {
    const ids = [...state.jobs.keys()].filter((id) => shouldPollJob(state.jobs.get(id)) || state.toolJobs.has(id));
    const results = await Promise.allSettled(ids.map(pollJob));
    const failed = results.find((result) => result.status === "rejected");
    if (failed) {
      $("connection-light").className = "status-light disconnected";
      $("connection-label").textContent = "状态更新暂不可用";
      $("job-hint").textContent = errorMessage(failed.reason);
    }
  } finally { state.polling = false; schedulePoll(); }
}
async function cancelJob() {
  const id = state.selectedJob;
  if (!id) return;
  const result = await api("/api/job/cancel", { id });
  notify(result.message || "已发出取消请求，正在等待作业退出。", "info");
  await pollJob(id);
  schedulePoll();
}

function runId(run) { return run.runId || run.RunId || run.id || ""; }
async function refreshRuns() {
  const result = await api("/api/runs");
  state.runs = asArray(result.runs);
  state.savePerfRunIds = new Set(asArray(result.savePerfRunIds));
  state.runCache.clear();
  const options = state.runs.map((run) => ({ value: runId(run), label: `${runId(run)} · ${run.status || run.Status || "未知状态"}${run.case ? " · " + run.case : ""}` }));
  const spRuns = state.runs.filter((run) => state.savePerfRunIds.has(runId(run)));
  const spOptions = spRuns.map((run) => ({ value: runId(run), label: `${runId(run)} · ${run.status || run.Status || "未知状态"}` }));
  fillSelect($("evidence-run"), options, "选择一轮运行");
  fillSelect($("performance-current"), options, "选择运行");
  fillSelect($("performance-baseline"), options, "使用结果自带比较");
  fillSelect($("sp-history-select"), spOptions, spOptions.length ? "选择一次存档体检记录" : "暂无存档体检记录");
  fillSelect($("sp-compare-select"), spOptions, "不对比");
}
async function getRun(id) {
  if (!id) throw new Error("请先选择一轮运行。");
  if (!state.runCache.has(id)) state.runCache.set(id, await api(`/api/run?id=${encodeURIComponent(id)}`));
  return state.runCache.get(id);
}
async function loadEvidence() {
  const id = value("evidence-run");
  if (!id) { $("evidence-summary").textContent = "选择记录后查看摘要和证据目录。"; return; }
  const result = await getRun(id);
  state.evidence = { id, result };
  const available = [];
  for (const [key, label] of [["record", "运行摘要"], ["result", "测试结果"], ["testPlanResult", "XML 计划结果"], ["launchStages", "启动阶段记录"], ["framePerformance", "帧性能证据"]]) {
    if (result[key] != null) available.push({ value: key, label });
  }
  for (const name of Object.keys(result.artifacts || {})) available.push({ value: "artifact:" + name, label: name });
  fillSelect($("evidence-file"), available, available.length ? null : "没有可读取的证据");
  const summary = $("evidence-summary");
  summary.replaceChildren();
  const record = result.record || {};
  summary.append(node("div", "mono", `Run ID：${id}`));
  const evidencePath = result.evidencePath || result.directory || record.evidence || record.evidencePath || record.runDirectory;
  if (evidencePath) summary.append(node("div", "mono muted", `证据：${evidencePath}`));
  if (asArray(result.errors).length) summary.append(node("div", "danger-text", result.errors.map((error) => typeof error === "string" ? error : json(error)).join("；")));
  if (asArray(result.files).length) summary.append(detailBlock("现有证据文件", result.files));
  showEvidence();
}
function showEvidence() {
  if (!state.evidence || state.evidence.id !== value("evidence-run")) throw new Error("请先选择运行记录。");
  const key = value("evidence-file");
  const content = key.startsWith("artifact:") ? state.evidence.result.artifacts?.[key.slice(9)] : state.evidence.result[key];
  $("evidence-content").hidden = content === undefined;
  if (content !== undefined) $("evidence-content").textContent = typeof content === "string" ? content : json(content);
}
function frameData(run) { return run.framePerformance || run.testPlanResult?.framePerformance || run.result?.framePerformance; }
function numeric(value, digits = 2) { return typeof value === "number" && Number.isFinite(value) ? value.toLocaleString("zh-CN", { maximumFractionDigits: digits }) : "—"; }
function spikeRate(summary) { return summary?.sampleCount > 0 ? summary.spikeCount * 1000 / summary.sampleCount : null; }
function stepIdentity(step) { return [step.caseId, step.phase, step.stepIndex, step.stepType].join(" / "); }
function appendTable(container, headers, rows) {
  const wrapper = node("div", "table-wrap");
  const table = node("table");
  const head = node("thead");
  const headRow = node("tr");
  for (const header of headers) headRow.append(node("th", "", header));
  head.append(headRow);
  const body = node("tbody");
  for (const cells of rows) {
    const row = node("tr");
    for (const cell of cells) row.append(node("td", "", cell));
    body.append(row);
  }
  table.append(head, body);
  wrapper.append(table);
  container.append(wrapper);
}
async function comparePerformance() {
  const currentId = value("performance-current");
  const baselineId = value("performance-baseline");
  const records = await Promise.all([getRun(currentId), baselineId ? getRun(baselineId) : Promise.resolve(null)]);
  const current = frameData(records[0]);
  const baseline = records[1] ? frameData(records[1]) : null;
  const target = $("performance-results");
  target.className = "";
  target.replaceChildren();
  if (!current) {
    target.append(node("div", "empty-state", "当前运行没有 framePerformance 证据；无渲染运行不会采集帧性能。"));
    return;
  }
  const status = node("div", "notice info", `采集状态：${labelStatus(current.status)}`);
  target.append(status);
  const summary = current.summary || {};
  const stats = node("div", "performance-stats");
  for (const [title, number, note] of [["已归属帧样本", summary.sampleCount, "帧"], ["P95 帧耗时", summary.p95Ms, "毫秒 / ms"], ["尖峰频率", spikeRate(summary), "每 1,000 帧"]]) {
    const card = node("div", "performance-stat");
    card.append(node("span", "", title), node("strong", "", numeric(number)), node("small", "", note));
    stats.append(card);
  }
  target.append(stats);
  if (baselineId) {
    if (!baseline) target.append(node("div", "notice warning", "参考运行没有帧性能证据。"));
    else {
      target.append(node("p", "help", "下表并排展示所选记录的逐步指标。回归判断以结果文件内记录的 comparison 为准，运行条件与采样口径详见原始证据。"));
      const prior = new Map(asArray(baseline.steps).map((step) => [stepIdentity(step), step]));
      const rows = asArray(current.steps).map((step) => {
        const good = prior.get(stepIdentity(step));
        const nowSummary = step.summary || {};
        const priorSummary = good?.summary || {};
        const delta = typeof nowSummary.p95Ms === "number" && typeof priorSummary.p95Ms === "number" ? nowSummary.p95Ms - priorSummary.p95Ms : null;
        return [stepIdentity(step), numeric(nowSummary.sampleCount, 0), numeric(priorSummary.sampleCount, 0), numeric(nowSummary.p95Ms), numeric(priorSummary.p95Ms), delta == null ? "—" : `${delta > 0 ? "+" : ""}${numeric(delta)}`, numeric(spikeRate(nowSummary)), numeric(spikeRate(priorSummary))];
      });
      appendTable(target, ["步骤", "当前帧数", "参考帧数", "当前 P95 / ms", "参考 P95 / ms", "差值 / ms", "当前尖峰 / 千帧", "参考尖峰 / 千帧"], rows);
    }
  }
  if (current.comparison) {
    const comparison = current.comparison;
    const tone = comparison.verdict === "regression_detected" ? "warning" : comparison.verdict === "insufficient_evidence" ? "info" : "";
    target.append(node("div", `notice ${tone}`, `已记录的基线结论：${labelStatus(comparison.verdict)}${comparison.reason ? " · " + comparison.reason : ""}`));
    if (asArray(comparison.steps).length) appendTable(target, ["步骤", "当前 P95 / ms", "基线 P95 / ms", "差值 / ms", "尖峰差 / 千帧", "结论"], comparison.steps.map((step) => [stepIdentity(step), numeric(step.current?.p95Ms), numeric(step.baseline?.p95Ms), numeric(step.p95DeltaMs), numeric(step.spikeDeltaPer1000Frames), step.reason || labelStatus(step.verdict)]));
  }
  if (asArray(current.slowestFrames).length) target.append(detailBlock("最慢帧与步骤归属", current.slowestFrames));
  target.append(detailBlock("完整 framePerformance 证据", current));
  if (baseline) target.append(detailBlock("参考 framePerformance 证据", baseline));
}

function parseJobOutput(job, id) {
  if (job.result && typeof job.result === "object") return job.result;
  let output = typeof job.output === "string" ? job.output : typeof job.stdout === "string" ? job.stdout : state.logs.get(id)?.lines.filter((line) => line.stream !== "stderr").map((line) => line.text).join("\n") || "";
  output = output.trim();
  try { return JSON.parse(output); } catch { return null; }
}
function finishToolJob(id, job, tool) {
  if (state.toolVersions.get(tool.kind) !== tool.version) return;
  const target = $(tool.kind === "find-step" ? "step-results" : "validate-results");
  target.replaceChildren();
  const result = parseJobOutput(job, id);
  if (job.exitCode !== 0 || !result) {
    target.append(node("div", "notice error", job.exitCode !== 0 ? `命令失败，退出码 ${job.exitCode ?? "未知"}。` : "输出未能解析为 JSON，可查看作业原始日志。"));
    const log = state.logs.get(id)?.lines.map((line) => line.text).join("\n") || job.error || "没有输出。";
    target.append(node("pre", "json-view", log));
    return;
  }
  if (tool.kind === "find-step") renderStepResult(target, result);
  else {
    target.append(node("div", "notice", `校验通过 · ${result.testCaseCount ?? "—"} 个用例 · ${result.stepCount ?? "—"} 个步骤`));
    target.append(node("pre", "json-view", json(result)));
  }
}
function renderStepResult(target, result) {
  if (result.step) {
    const step = result.step;
    const card = node("article", "step-result");
    card.append(node("h3", "", step.name), node("p", "", `类型：${step.kind} · result：${step.resultPolicy}`));
    const attributes = [];
    for (const [name, type] of Object.entries(step.required || {})) attributes.push([name, type, "必填"]);
    for (const [name, type] of Object.entries(step.optional || {})) attributes.push([name, type, "可选"]);
    if (attributes.length) appendTable(card, ["属性", "类型", "要求"], attributes);
    if (step.children) card.append(node("p", "", `子节点：${json(step.children)}`));
    if (step.documentation) card.append(node("p", "mono muted", step.documentation));
    const example = step.example;
    if (example) {
      if (example.path || example.source) card.append(node("p", "mono muted", example.path || example.source));
      card.append(node("pre", "json-view", typeof example === "string" ? example : example.xml || json(example)));
    } else if (step.template) card.append(node("pre", "json-view", step.template));
    const sample = typeof example === "string" ? example : example?.xml || step.template;
    const actionRow = node("div", "button-row");
    if (sample) {
      const copy = node("button", "text-button", "复制 XML 片段");
      copy.type = "button";
      copy.addEventListener("click", () => void busy(copy, async () => { await navigator.clipboard.writeText(sample); notify("XML 片段已复制。", ""); }));
      actionRow.append(copy);
    }
    const addToBuilder = node("button", "text-button", "+ 加入计划");
    addToBuilder.type = "button";
    addToBuilder.addEventListener("click", () => void busy(addToBuilder, () => appendStepToBuilder(step)));
    actionRow.append(addToBuilder);
    card.append(actionRow);
    target.append(card);
  } else {
    target.append(node("p", "lookup-summary", `找到 ${result.total ?? 0} 个步骤，当前显示 ${asArray(result.matches).length} 项（点击「+ 加入计划」可添加到右侧）：`));
    for (const match of asArray(result.matches)) {
      const card = node("article", "step-result");
      card.append(node("h3", "", match.name));
      if (match.summary) card.append(node("p", "step-summary-text", match.summary));
      const row = node("div", "button-row");
      const addBtn = node("button", "button secondary small", "+ 加入计划");
      addBtn.type = "button";
      addBtn.addEventListener("click", () => void busy(addBtn, () => appendStepToBuilder({ name: match.name, required: {} })));
      const detailBtn = node("button", "text-button", "查看详细参数 →");
      detailBtn.type = "button";
      detailBtn.addEventListener("click", () => void busy(detailBtn, async () => {
        $("step-query").value = match.name;
        await runTool("find-step");
      }));
      row.append(addBtn, detailBtn);
      card.append(row);
      target.append(card);
    }
  }
  target.append(detailBlock("原始返回数据", result));
}
async function runTool(kind, inline = false) {
  if (kind === "validate") clearTimeout(state.validationTimer);
  const version = (state.toolVersions.get(kind) || 0) + 1;
  state.toolVersions.set(kind, version);
  const target = $(kind === "find-step" ? "step-results" : "validate-results");
  target.replaceChildren(node("div", "empty-state", "正在执行离线检查…"));
  const request = kind === "find-step" ? { kind, query: value("step-query"), limit: Number(value("step-limit")) } : value("validate-source") === "xml" ? { kind, xml: $("validate-xml").value } : { kind, plan: value("validate-path") };
  if (request.xml !== undefined && !request.xml.trim()) { target.replaceChildren(node("div", "empty-state", "请输入完整的 TestPlan XML。")); return; }
  if (kind === "validate") state.validationPending = false;
  try { await startCommand(request, { kind, version, inline }); }
  catch (error) { target.replaceChildren(node("div", "notice error", errorMessage(error))); throw error; }
}
function scheduleValidation() {
  clearTimeout(state.validationTimer);
  if (value("validate-source") !== "xml") return;
  state.validationPending = true;
  state.validationTimer = setTimeout(() => {
    if ([...state.toolJobs.values()].some((tool) => tool.kind === "validate")) return;
    void runTool("validate", true).catch(() => {});
  }, 900);
}

// ===================== 方案 A（模板保存与一键运行）+ 方案 B（可视化积木步骤微调） =====================
async function refreshTemplates() {
  const result = await api("/api/plans/templates");
  state.templates = asArray(result.templates);
  fillSelect($("plan-template-select"), state.templates.map((t, i) => ({
    value: String(i),
    label: `${t.source === "saved" ? "[已保存] " : "[示例] "}${t.name}`
  })), state.templates.length ? "选择一个模板或已保存计划" : "暂无可用模板");
}
function createBlankPlan() {
  const skeleton = `<TestPlan version="1">\n  <TestCase id="MyMod.CustomCheck" description="自定义测试计划">\n    <Arrange />\n    <Act>\n      <WaitTicks ticks="60" />\n    </Act>\n    <Assert />\n  </TestCase>\n</TestPlan>\n`;
  $("validate-source").value = "xml";
  $("validate-xml-panel").hidden = false;
  $("validate-path-label").hidden = true;
  $("validate-path").disabled = true;
  $("validate-xml").value = skeleton;
  $("plan-save-name").value = "my-custom-plan.xml";
  syncBuilderFromXml(false);
  scheduleValidation();
  notify("已创建空白计划，现在可以在左侧步骤目录中点击「+ 加入计划」添加步骤。", "");
}
function loadSelectedTemplate() {
  const idx = Number(value("plan-template-select"));
  const tpl = state.templates[idx];
  if (!tpl) throw new Error("请先在下拉框中选择一个模板。");
  $("validate-source").value = "xml";
  $("validate-xml-panel").hidden = false;
  $("validate-path-label").hidden = true;
  $("validate-path").disabled = true;
  $("validate-xml").value = tpl.xml;
  $("plan-save-name").value = tpl.source === "saved" ? tpl.name : `custom-${tpl.name}`;
  syncBuilderFromXml(true);
  scheduleValidation();
  notify(`已载入模板：${tpl.name}`, "");
}
async function saveCurrentPlan(andRun) {
  const xml = $("validate-xml").value;
  if (!xml.trim()) throw new Error("当前 XML 为空，请先载入模板或编写计划。");
  const name = value("plan-save-name") || "my-plan.xml";
  const result = await api("/api/plans/save", { name, xml });
  await refreshTemplates();
  if (!result.valid) {
    notify(`计划已保存到 ${result.path}，但静态校验未通过，请先修正错误再运行。`, "warning");
    if (result.validation) $("validate-results").replaceChildren(node("div", "notice error", "静态校验未通过"), node("pre", "json-view", json(result.validation)));
    return;
  }
  notify(`计划已保存并通过静态校验：${result.path}`, "");
  if (andRun) {
    applyQuickMode("xml");
    $("run-plan").value = result.path;
    location.hash = "runs";
    notify("计划已填入运行页，点击「开始测试」即可执行。", "");
  }
}
function parsePlanXml(xmlText) {
  const doc = new DOMParser().parseFromString(xmlText, "application/xml");
  const err = doc.querySelector("parsererror");
  if (err) throw new Error("XML 语法解析失败，请检查标签闭合。");
  return doc;
}
function serializePlanXml(doc) {
  const raw = new XMLSerializer().serializeToString(doc);
  return formatSimpleXml(raw);
}
function formatSimpleXml(xml) {
  const clean = xml.replace(/>\s+</g, "><").trim();
  const tokens = clean.replace(/(>)(<)(\/*)/g, "$1\n$2$3").split("\n");
  let indent = 0;
  const out = [];
  for (const token of tokens) {
    if (/^<\/.+>/.test(token)) indent = Math.max(0, indent - 1);
    out.push("  ".repeat(indent) + token);
    if (/^<[^!?/][^>]*[^/]>$/.test(token) && !/<\/.+>$/.test(token)) indent++;
  }
  return out.join("\n") + "\n";
}
function updatePlanOverview(doc) {
  if (!doc) { $("plan-overview").textContent = "载入模板或编写 XML 后，这里会显示用例和步骤概览。"; return; }
  const cases = [...doc.querySelectorAll("TestCase")];
  let stepCount = 0;
  for (const c of cases) {
    for (const phase of ["Arrange", "Act", "Assert", "Cleanup"]) {
      const p = c.querySelector(`:scope > ${phase}`);
      if (p) stepCount += p.children.length;
    }
  }
  $("plan-overview").textContent = `当前计划包含 ${cases.length} 个用例、共 ${stepCount} 个步骤；可从左侧步骤目录继续添加，修改完成后点击「保存并运行 ↗」。`;
}
function syncBuilderFromXml(silent = false) {
  const xml = $("validate-xml").value.trim();
  const errBox = $("visual-builder-error");
  const container = $("visual-builder-cases");
  errBox.hidden = true;
  if (!xml) {
    state.builderDoc = null;
    updatePlanOverview(null);
    container.replaceChildren(node("div", "empty-state", "载入模板或粘贴 XML 后，可在此查看和修改步骤。"));
    return;
  }
  try {
    state.builderDoc = parsePlanXml(xml);
    updatePlanOverview(state.builderDoc);
    renderVisualBuilder();
  } catch (error) {
    state.builderDoc = null;
    updatePlanOverview(null);
    if (!silent) { errBox.textContent = errorMessage(error); errBox.hidden = false; }
  }
}
function commitBuilderToXml() {
  if (!state.builderDoc) return;
  $("validate-xml").value = serializePlanXml(state.builderDoc);
  updatePlanOverview(state.builderDoc);
  scheduleValidation();
}
function renderVisualBuilder() {
  const container = $("visual-builder-cases");
  container.replaceChildren();
  const doc = state.builderDoc;
  if (!doc) return;
  const cases = [...doc.querySelectorAll("TestCase")];
  if (!cases.length) {
    container.append(node("div", "empty-state", "当前 XML 中未找到 <TestCase> 节点。"));
    return;
  }
  const phaseLabels = { Arrange: "准备（Arrange）", Act: "执行（Act）", Assert: "断言（Assert）", Cleanup: "清理（Cleanup）" };
  for (const testCase of cases) {
    const caseBox = node("div", "builder-case");
    const header = node("div", "builder-case-header");
    header.append(node("strong", "", `用例：${testCase.getAttribute("id") || "未命名"}`), node("span", "muted", testCase.getAttribute("description") || ""));
    caseBox.append(header);
    for (const phaseName of ["Arrange", "Act", "Assert", "Cleanup"]) {
      const phaseEl = testCase.querySelector(`:scope > ${phaseName}`);
      const steps = phaseEl ? [...phaseEl.children] : [];
      if (!steps.length) continue;
      const phaseBox = node("div", "builder-phase");
      phaseBox.append(node("div", "builder-phase-title", phaseLabels[phaseName]));
      const list = node("div", "builder-step-list");
      steps.forEach((stepEl, idx) => {
        const card = node("div", "builder-step-card");
        const head = node("div", "builder-step-head");
        head.append(node("strong", "mono", `#${idx + 1} <${stepEl.tagName}>`));
        const ops = node("div", "button-row");
        const up = node("button", "text-button", "↑"); up.type = "button"; up.disabled = idx === 0;
        up.addEventListener("click", () => { phaseEl.insertBefore(stepEl, steps[idx - 1]); commitBuilderToXml(); renderVisualBuilder(); });
        const down = node("button", "text-button", "↓"); down.type = "button"; down.disabled = idx === steps.length - 1;
        down.addEventListener("click", () => { phaseEl.insertBefore(steps[idx + 1], stepEl); commitBuilderToXml(); renderVisualBuilder(); });
        const addAttr = node("button", "text-button", "+ 属性"); addAttr.type = "button";
        addAttr.addEventListener("click", () => void busy(addAttr, async () => {
          const attrName = await askText("添加步骤属性", "属性名（例如 timeoutMs、result）", "");
          if (!attrName) return;
          if (!/^[A-Za-z_][A-Za-z0-9_.-]*$/.test(attrName)) throw new Error("属性名格式无效。");
          stepEl.setAttribute(attrName, "");
          commitBuilderToXml(); renderVisualBuilder();
        }));
        const del = node("button", "text-button danger-text", "删除"); del.type = "button";
        del.addEventListener("click", () => { stepEl.remove(); commitBuilderToXml(); renderVisualBuilder(); });
        ops.append(up, down, addAttr, del);
        head.append(ops);
        card.append(head);
        const attrs = node("div", "builder-attrs");
        for (const attr of [...stepEl.attributes]) {
          const row = node("label", "builder-attr-row");
          row.append(node("span", "mono muted", attr.name));
          const input = node("input");
          input.type = "text"; input.value = attr.value; input.spellcheck = false;
          input.addEventListener("input", () => { stepEl.setAttribute(attr.name, input.value); commitBuilderToXml(); });
          row.append(input);
          attrs.append(row);
        }
        if (stepEl.attributes.length) card.append(attrs);
        list.append(card);
      });
      phaseBox.append(list);
      caseBox.append(phaseBox);
    }
    container.append(caseBox);
  }
}
function appendStepToBuilder(stepMeta) {
  if (!state.builderDoc) {
    const skeleton = `<TestPlan version="1">\n  <TestCase id="Custom.Case">\n    <Arrange />\n    <Act />\n    <Assert />\n  </TestCase>\n</TestPlan>\n`;
    $("validate-xml").value = skeleton;
    syncBuilderFromXml(false);
  }
  const doc = state.builderDoc;
  if (!doc) throw new Error("请先修正当前 XML 语法错误。");
  const testCase = doc.querySelector("TestCase");
  if (!testCase) throw new Error("当前计划缺少 <TestCase> 节点。");
  const isAssert = String(stepMeta.name || "").startsWith("Assert") || String(stepMeta.kind || "").toLowerCase().includes("assert");
  const phaseName = isAssert ? "Assert" : "Act";
  let phaseEl = testCase.querySelector(`:scope > ${phaseName}`);
  if (!phaseEl) { phaseEl = doc.createElement(phaseName); testCase.append(phaseEl); }
  const el = doc.createElement(stepMeta.name);
  for (const attrName of Object.keys(stepMeta.required || {})) el.setAttribute(attrName, "");
  phaseEl.append(el);
  commitBuilderToXml();
  renderVisualBuilder();
  scrollAndFlash($("visual-builder-panel"));
  notify(`已将 <${stepMeta.name}> 添加到右侧 ${phaseName} 阶段。`, "");
}
async function promptAddStepToBuilder() {
  const stepName = await askText("添加 XML 步骤", "输入完整步骤名（例如 WaitTicks、FindPawn、AssertEquals）", "WaitTicks");
  if (!stepName) return;
  if (!/^[A-Za-z][A-Za-z0-9_]*$/.test(stepName)) throw new Error("步骤名只能包含字母、数字或下划线。");
  appendStepToBuilder({ name: stepName, required: {} });
}

function applyTheme(theme) {
  const mode = theme === "light" ? "light" : "dark";
  document.documentElement.dataset.theme = mode;
  const button = $("theme-toggle");
  if (button) button.textContent = state.lang === "en" ? (mode === "light" ? "🌙 Dark" : "☀ Light") : (mode === "light" ? "🌙 夜间模式" : "☀ 白天模式");
  try { localStorage.setItem("rath-panel-theme", mode); } catch { }
}
function initTheme() {
  let saved = "";
  try { saved = localStorage.getItem("rath-panel-theme") || ""; } catch { }
  if (saved !== "light" && saved !== "dark") {
    saved = window.matchMedia && window.matchMedia("(prefers-color-scheme: light)").matches ? "light" : "dark";
  }
  applyTheme(saved);
}
// ===================== 专属「存档性能检测」页面逻辑 =====================
function renderSavePerfPreflight(env) {
  const storage = env?.storage || {};
  const runtimeMode = storage.runtimeMode || {};
  const isLightweight = runtimeMode.executionMode === "Lightweight";
  const slots = asArray(env?.pool?.Slots);
  const ready = slots.some((s) => s.Status === "Ready");
  const activeSlot = slots.find((s) => ["Active", "Leased", "Running"].includes(s.Status));
  const online = storage.online === true;
  const warn = $("sp-preflight-warning");
  if (isLightweight) {
    if (!online) {
      badge($("sp-ready-badge"), "测试已暂停", "warning");
      warn.hidden = false;
      warn.className = "notice warning";
      warn.textContent = storage.reason || "请先确认已绑定的测试盘在线。";
    } else if (runtimeMode.lightweightActive) {
      badge($("sp-ready-badge"), `轻量模式运行中（${runtimeMode.lightweightActiveRunId || "后台任务"}）`, "neutral");
      warn.hidden = false;
      warn.className = "notice info";
      warn.replaceChildren(
        document.createTextNode(`轻量直连任务（${runtimeMode.lightweightActiveRunId || "未知轮次"}）正在运行，请等待完成后再启动新检测。`)
      );
    } else if (storage.rimWorldVersion) {
      badge($("sp-ready-badge"), "轻量直连已就绪", "");
      warn.hidden = true;
    } else {
      badge($("sp-ready-badge"), "请先配置游戏目录", "warning");
      warn.hidden = false;
      warn.className = "notice warning";
      warn.replaceChildren(
        document.createTextNode("轻量直连模式尚未检测到有效游戏目录，请先在「01 环境与存储」确认 RimWorld 安装目录。 "),
        (() => {
          const btn = node("button", "text-button", "前往环境与存储 →");
          btn.type = "button";
          btn.addEventListener("click", () => { location.hash = "environment"; });
          return btn;
        })()
      );
    }
    $("sp-start").disabled = false;
    return;
  }
  if (activeSlot) {
    badge($("sp-ready-badge"), `槽位运行中（${activeSlot.RunId || "后台任务"}）`, "neutral");
    warn.hidden = false;
    warn.className = "notice info";
    warn.replaceChildren(
      document.createTextNode(`后台任务（${activeSlot.RunId || "未知轮次"}${activeSlot.GamePid ? ` · 游戏 PID ${activeSlot.GamePid}` : ""}）正在占用测试槽位，右侧已同步实时进度，请等待完成后再启动新检测。`)
    );
    $("sp-start").disabled = false;
  } else if (online && ready && storage.rimWorldVersion) {
    badge($("sp-ready-badge"), "槽位已就绪", "");
    warn.hidden = true;
    $("sp-start").disabled = false;
  } else {
    badge($("sp-ready-badge"), "请先完成环境准备", "warning");
    warn.hidden = false;
    warn.className = "notice warning";
    warn.replaceChildren(
      document.createTextNode("尚未检测到可用测试槽位或游戏目录，请先在「01 环境与存储」同步 1 号槽位。 "),
      (() => {
        const btn = node("button", "text-button", "前往环境与存储 →");
        btn.type = "button";
        btn.addEventListener("click", () => { location.hash = "environment"; });
        return btn;
      })()
    );
    $("sp-start").disabled = false;
  }
}
function isVanillaPackage(packageId) {
  return /^ludeon\.rimworld(\.|$)/i.test(String(packageId || "").trim());
}
function mergeModNames(source) {
  if (!source) return;
  if (Array.isArray(source)) {
    for (const item of source) {
      const pid = String(item?.packageId || "").trim().toLowerCase();
      const name = String(item?.name || "").trim();
      if (pid && name && name.toLowerCase() !== pid) state.modNameMap.set(pid, name);
    }
  } else if (typeof source === "object") {
    for (const [k, v] of Object.entries(source)) {
      const pid = String(k || "").trim().toLowerCase();
      const name = String(v || "").trim();
      if (pid && name) state.modNameMap.set(pid, name);
    }
  }
}
function modDisplayName(packageId) {
  const raw = String(packageId || "").trim();
  if (!raw) return "未归因";
  return state.modNameMap.get(raw.toLowerCase()) || raw;
}
async function refreshSavePerfPlayerState() {
  const game = value("rimworld-path");
  const result = await api("/api/save-perf/player-state" + (game ? `?rimWorldPath=${encodeURIComponent(game)}` : ""));
  state.spPlayer = result;
  mergeModNames(result.modNames);
  mergeModNames(result.activeMods);
  const saves = asArray(result.saves);
  fillSelect($("sp-save-select"), saves.map((s) => {
    const mb = (s.sizeBytes / (1024 * 1024)).toFixed(1);
    return { value: s.path, label: `${s.name}（${mb} MB · ${prettyTime(s.lastWriteUtc)}）` };
  }), saves.length ? "自动使用最新存档（或点此选择指定存档）" : "未在默认存档目录找到 .rws，可在下方手动输入路径");
}
async function importSaveFileMods() {
  const savePath = value("sp-save-path") || value("sp-save-select") || state.spPlayer?.saves?.[0]?.path || "";
  if (!savePath) throw new Error("请先选择一个 .rws 存档，或在上方填入存档路径。");
  const result = await api("/api/save-perf/read-save-mods", { savePath });
  const mods = asArray(result.mods);
  if (!mods.length) throw new Error("该存档头部未包含 MOD 列表信息。");
  mergeModNames(mods);
  state.spMods = mods.map((m) => ({ packageId: m.packageId, name: m.name || modDisplayName(m.packageId), checked: true }));
  $("sp-mod-toolbar").hidden = false;
  $("sp-mod-list").hidden = false;
  renderSavePerfMods();
  notify(`已从存档读取 ${state.spMods.length} 个 MOD${result.gameVersion ? "（存档版本 " + result.gameVersion + "）" : ""}。`, "");
}
function importCurrentPlayerMods() {
  const mods = asArray(state.spPlayer?.activeMods);
  if (!mods.length) throw new Error("未在默认 RimWorld 配置目录找到当前启用的 MOD 列表（ModsConfig.xml）。");
  state.spMods = mods.map((m) => ({ packageId: m.packageId, name: m.name || m.packageId, checked: true }));
  $("sp-mod-toolbar").hidden = false;
  $("sp-mod-list").hidden = false;
  renderSavePerfMods();
  notify(`已导入你当前启用的 ${state.spMods.length} 个 MOD（仅用于本次独立测试副本）。`, "");
}
function renderSavePerfMods() {
  const list = $("sp-mod-list");
  list.replaceChildren();
  list.classList.toggle("expanded", state.spModsExpanded);
  $("sp-mod-expand").textContent = state.spModsExpanded ? "收起列表" : "展开全部";
  const filter = value("sp-mod-filter").toLowerCase();
  const enabledCount = state.spMods.filter((m) => m.checked).length;
  $("sp-mod-summary").textContent = `已载入 ${state.spMods.length} 个 MOD，当前勾选 ${enabledCount} 个用于本次测试（悬停可查看 packageId）。`;
  state.spMods.forEach((mod, index) => {
    if (filter && !mod.name.toLowerCase().includes(filter) && !mod.packageId.toLowerCase().includes(filter)) return;
    const row = node("label", `sp-mod-row${mod.checked ? "" : " unchecked"}`);
    row.title = `${mod.name}\n(${mod.packageId})`;
    const box = node("input");
    box.type = "checkbox";
    box.checked = mod.checked;
    box.addEventListener("change", () => { mod.checked = box.checked; renderSavePerfMods(); });
    row.append(box, node("span", "sp-mod-idx", String(index + 1).padStart(2, "0")), node("span", "sp-mod-title", mod.name));
    list.append(row);
  });
}
async function startSavePerfCheck() {
  const savePath = value("sp-save-path") || value("sp-save-select");
  const launchMode = $("sp-nowindow").checked ? "NoWindow" : "Foreground";
  const deep = $("sp-deep").checked;
  const request = {
    kind: "profile-save",
    rimWorldPath: value("rimworld-path"),
    launchMode,
    deep
  };
  if (value("workshop-path")) request.workshopPath = value("workshop-path");
  if (savePath) request.savePath = savePath;
  if (state.spMods.length > 0) {
    const selectedIds = state.spMods.filter((m) => m.checked).map((m) => m.packageId);
    if (!selectedIds.length) throw new Error("请至少勾选一个核心 MOD（如 ludeon.rimworld）。");
    const prepared = await api("/api/save-perf/prepare-profile", { activeMods: selectedIds });
    request.profilePath = prepared.profilePath;
  }
  const id = await startCommand(request, { kind: "saveperf-ui", version: 1, inline: true });
  state.spJobId = id;
  $("sp-job-cancel").disabled = false;
  renderSavePerfJobStatus(state.jobs.get(id), state.logs.get(id));
  notify(`存档性能检测已启动（${launchMode === "NoWindow" ? "无窗口模式" : "前台窗口模式"}）。`, "");
}
function renderSavePerfJobStatus(job, log) {
  if (!job) return;
  badge($("sp-job-status"), labelStatus(job.status), jobTone(job));
  $("sp-job-meta").textContent = [job.id || job.jobId, job.exitCode != null ? `退出码 ${job.exitCode}` : "", prettyTime(job.startedAt)].filter(Boolean).join(" · ");
  $("sp-job-cancel").disabled = job.canCancel === false || isTerminal(job);
  const out = $("sp-job-log");
  const deduped = [];
  for (const l of (log?.lines || [])) {
    const line = `${l.stream === "stderr" ? "[stderr] " : ""}${l.text}`;
    if (deduped.length && deduped[deduped.length - 1] === line) continue;
    deduped.push(line);
  }
  out.textContent = deduped.length ? deduped.join("\n") : "正在启动检测任务…";
  out.scrollTop = out.scrollHeight;
  const box = $("sp-live-box");
  const live = job.liveProgress;
  box.hidden = false;
  const strip = $("sp-stage-strip");
  strip.replaceChildren();
  const ls = live?.launchStages || {};
  const proven = new Set(asArray(ls.stages).filter((s) => s.status === "proven").map((s) => s.stage || s.name));
  const stages = [
    { label: "① 准备副本", done: proven.has("inputsPrepared") || proven.has("gameProcess") },
    { label: "② 领取槽位", done: proven.has("poolAdmission") || proven.has("gameProcess") },
    { label: "③ 启动读档", done: proven.has("gameReady") || proven.has("savePerformance") },
    { label: "④ 三档采样", done: proven.has("savePerformance") || (isTerminal(job) && job.exitCode === 0) },
    { label: "⑤ 生成报告", done: isTerminal(job) && job.exitCode === 0 }
  ];
  let activeSet = false;
  for (const s of stages) {
    let cls = "stage-pill";
    if (ls.blockedAt && !s.done && !activeSet) { cls += " blocked"; activeSet = true; }
    else if (s.done) cls += " done";
    else if (!isTerminal(job) && !activeSet) { cls += " active"; activeSet = true; }
    strip.append(node("div", cls, s.label));
  }
  const telBox = $("sp-telemetry-strip");
  telBox.replaceChildren();
  const tel = live?.telemetry;
  const parts = [];
  if (ls.gamePid) parts.push(`游戏 PID：${ls.gamePid}`);
  if (tel?.ticksGame != null) parts.push(`Tick：${tel.ticksGame}`);
  if (tel?.workingSetMb != null) parts.push(`内存：${numeric(tel.workingSetMb, 0)} MB`);
  if (ls.cause) parts.push(`阻塞：${ls.cause}`);
  telBox.hidden = parts.length === 0;
  for (const p of parts) telBox.append(node("span", "", p));
}
async function loadSavePerfReport() {
  const id = value("sp-history-select");
  if (!id) throw new Error("请先选择一条体检记录。");
  const compareId = value("sp-compare-select");
  const current = await getRun(id);
  state.spCurrentReport = current.savePerformance || null;
  state.spCurrentRunId = id;
  if (compareId && compareId !== id) {
    const ref = await getRun(compareId);
    state.spCompareReport = ref.savePerformance || null;
    state.spCompareRunId = compareId;
  } else {
    state.spCompareReport = null;
    state.spCompareRunId = "";
  }
  renderSavePerfReportView();
}
function renderSavePerfReportView() {
  const report = state.spCurrentReport;
  const id = state.spCurrentRunId;
  const body = $("sp-report-body");
  body.replaceChildren();
  $("sp-compare-box").hidden = true;
  $("sp-copy-md").disabled = !report;
  if (!report) {
    body.append(node("div", "empty-state", "该运行记录不包含存档性能报告（SavePerfReport.json）。"));
    return;
  }
  const ignoreVanilla = $("sp-ignore-vanilla")?.checked !== false;
  const labels = { Paused: "暂停", Normal: "1x 正常速", Superfast: "3x 三倍速" };
  const activeMeasurement = report.deepMeasurement || report.measurement;
  const phases = asArray(activeMeasurement?.phases);
  if (phases.length) {
    const grid = node("div", "sp-phase-grid");
    for (const p of phases) {
      const c = node("div", "sp-phase-card");
      c.append(
        node("strong", "", labels[p.speed] || p.speed),
        node("div", "muted", `状态：${p.reason || p.status || "完成"}`),
        node("div", "", `TPS：${numeric(p.metrics?.tps, 1)} · FPS：${numeric(p.metrics?.fps, 1)}`),
        node("div", "muted", `P95 帧耗时：${numeric(p.frames?.p95Ms, 2)} ms · GC 停顿：${numeric(p.metrics?.gcPauseMs, 2)} ms`)
      );
      grid.append(c);
    }
    body.append(grid);
  }
  const focusPhase = phases.find((p) => p.speed === "Superfast" && p.metrics) || phases.find((p) => p.metrics);
  if (focusPhase) {
    const rawMods = asArray(focusPhase.byMod);
    const mods = (ignoreVanilla ? rawMods.filter((m) => !isVanillaPackage(m.packageId)) : rawMods).slice(0, 12);
    if (mods.length) {
      body.append(node("h3", "", `高消耗 MOD 排行（${labels[focusPhase.speed] || focusPhase.speed}${ignoreVanilla ? " · 已忽略原版" : ""}）`));
      const maxMs = Math.max(...mods.map((m) => Number(m.selfMs) || 0), 1);
      for (const m of mods) {
        const row = node("div", "sp-bar-row");
        const track = node("div", "sp-bar-track");
        const fill = node("div", "sp-bar-fill");
        fill.style.width = `${Math.max(4, Math.min(100, ((Number(m.selfMs) || 0) / maxMs) * 100)).toFixed(1)}%`;
        track.append(fill);
        const modLabel = node("span", "", modDisplayName(m.packageId));
        if (m.packageId) modLabel.title = m.packageId;
        row.append(modLabel, track, node("span", "mono", `${numeric(m.selfMs, 2)} ms`));
        body.append(row);
      }
    }
    const rawMethods = asArray(focusPhase.topMethods);
    const methods = (ignoreVanilla
      ? rawMethods.filter((row) => {
        const ids = asArray(row.identities);
        return !(ids.length > 0 && ids.every((x) => isVanillaPackage(x.packageId)));
      })
      : rawMethods).slice(0, 20);
    if (methods.length) {
      body.append(node("h3", "", `高消耗方法与组件明细${ignoreVanilla ? "（已忽略原版）" : ""}`));
      appendTable(body, ["方法 / 组件", "自身累计耗时（ms）", "归属 MOD"], methods.map((row) => {
        const ids = asArray(row.identities);
        const owner = ids.length === 1 ? modDisplayName(ids[0].packageId) : ids.length > 1 ? ids.map((x) => modDisplayName(x.packageId)).slice(0, 2).join(" / ") : "未归因";
        return [row.label || "未知", numeric(row.selfMs, 2), owner];
      }));
    }
    const allocs = asArray(focusPhase.topAllocationTypes).slice(0, 10);
    if (allocs.length) {
      body.append(node("h3", "", "内存分配热点类型（GC 压力来源）"));
      appendTable(body, ["类型", "分配字节"], allocs.map((a) => [a.type, numeric(a.bytes, 0)]));
    }
  }
  if (state.spCompareReport && state.spCompareRunId) {
    const refPhases = asArray((state.spCompareReport.deepMeasurement || state.spCompareReport.measurement)?.phases);
    const refFocus = refPhases.find((p) => p.speed === focusPhase?.speed && p.metrics) || refPhases.find((p) => p.metrics);
    if (focusPhase && refFocus) {
      const dtps = (Number(focusPhase.metrics?.tps) || 0) - (Number(refFocus.metrics?.tps) || 0);
      const dp95 = (Number(focusPhase.frames?.p95Ms) || 0) - (Number(refFocus.frames?.p95Ms) || 0);
      const cmp = $("sp-compare-box");
      cmp.replaceChildren(
        node("strong", "", `对比结果（当前 ${id} 对比 参考 ${state.spCompareRunId} · ${labels[focusPhase.speed] || focusPhase.speed}）`),
        node("div", "", `TPS 变化：${dtps >= 0 ? "+" : ""}${numeric(dtps, 1)} ｜ P95 帧耗时变化：${dp95 >= 0 ? "+" : ""}${numeric(dp95, 2)} ms`)
      );
      cmp.hidden = false;
    }
  }
}
async function copySavePerfMarkdown() {
  const report = state.spCurrentReport;
  if (!report) throw new Error("暂无可复制的体检报告。");
  const ignoreVanilla = $("sp-ignore-vanilla")?.checked !== false;
  const m = report.deepMeasurement || report.measurement;
  const phases = asArray(m?.phases);
  const linesOut = [`# RimWorld 存档性能检测报告 (${state.spCurrentRunId})`, ""];
  linesOut.push("| 档位 | FPS | TPS | P95 帧耗时(ms) | GC 停顿(ms) |", "| --- | ---: | ---: | ---: | ---: |");
  for (const p of phases) {
    linesOut.push(`| ${p.speed} | ${numeric(p.metrics?.fps, 1)} | ${numeric(p.metrics?.tps, 1)} | ${numeric(p.frames?.p95Ms, 2)} | ${numeric(p.metrics?.gcPauseMs, 2)} |`);
  }
  const focus = phases.find((p) => p.speed === "Superfast" && p.metrics) || phases.find((p) => p.metrics);
  if (focus) {
    const mods = (ignoreVanilla ? asArray(focus.byMod).filter((r) => !isVanillaPackage(r.packageId)) : asArray(focus.byMod)).slice(0, 10);
    if (mods.length) {
      linesOut.push("", `## 高消耗 MOD 排行${ignoreVanilla ? "（已忽略原版）" : ""}`, "");
      for (const row of mods) linesOut.push(`- ${modDisplayName(row.packageId)} (\`${row.packageId}\`): ${numeric(row.selfMs, 2)} ms`);
    }
    const methods = (ignoreVanilla ? asArray(focus.topMethods).filter((r) => { const ids = asArray(r.identities); return !(ids.length > 0 && ids.every((x) => isVanillaPackage(x.packageId))); }) : asArray(focus.topMethods)).slice(0, 10);
    if (methods.length) {
      linesOut.push("", `## 高消耗方法 / 组件 Top 10${ignoreVanilla ? "（已忽略原版）" : ""}`, "");
      for (const row of methods) {
        const ids = asArray(row.identities);
        const owner = ids.length === 1 ? modDisplayName(ids[0].packageId) : "未归因";
        linesOut.push(`- \`${row.label}\` (${owner}): ${numeric(row.selfMs, 2)} ms`);
      }
    }
  }
  await navigator.clipboard.writeText(linesOut.join("\n"));
  notify("已复制 Markdown 体检报告到剪贴板。", "");
}

function connectPresence() {
  if (typeof EventSource === "undefined") return;
  try { state.presence?.close(); } catch { }
  const source = new EventSource("/api/presence");
  source.addEventListener("ready", () => {
    $("connection-light").className = "status-light connected";
    $("connection-label").textContent = "本地服务已连接";
  });
  source.onerror = () => {
    if (source.readyState === EventSource.CLOSED) {
      $("connection-light").className = "status-light disconnected";
      $("connection-label").textContent = "本地服务已断开";
    }
  };
  state.presence = source;
}
async function stopServer() {
  if (state.serverStopped) return;
  if (!window.confirm("确定停止本地控制面板后台服务？\n（正在运行的测试任务仍会由启动器安全完成，不会被强杀。）")) return;
  try { state.presence?.close(); } catch { }
  clearTimeout(state.pollTimer);
  await api("/api/shutdown", {});
  state.serverStopped = true;
  const btn = $("stop-server");
  btn.disabled = true;
  btn.textContent = "服务已停止";
  $("connection-light").className = "status-light disconnected";
  $("connection-label").textContent = "本地服务已停止";
  notify("本地控制面板后台服务已停止，现在可以直接关闭此浏览器标签页。", "warning");
}
function setupEvents() {
  window.addEventListener("hashchange", showPage);
  window.addEventListener("pagehide", () => { try { state.presence?.close(); } catch { } });
  $("lang-toggle").addEventListener("click", () => {
    setLanguage(state.lang === "en" ? "zh" : "en");
  });
  $("theme-toggle").addEventListener("click", () => {
    const current = document.documentElement.dataset.theme === "light" ? "light" : "dark";
    applyTheme(current === "light" ? "dark" : "light");
  });
  bind("stop-server", "click", stopServer);
  window.addEventListener("beforeunload", (event) => { if (state.dirty) { event.preventDefault(); event.returnValue = ""; } });
  document.addEventListener("visibilitychange", () => schedulePoll());
  bind("refresh-all", "click", refreshAll);
  const bindMetricJump = (cardId, targetId, focusId) => {
    const el = $(cardId);
    const go = () => scrollAndFlash($(targetId), focusId ? $(focusId) : null);
    el.addEventListener("click", go);
    el.addEventListener("keydown", (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); go(); } });
  };
  bindMetricJump("metric-card-data", "env-config-card", "data-root");
  bindMetricJump("metric-card-slots", "pool-config-card", "pool-slot-count");
  bindMetricJump("metric-card-concurrency", "pool-config-card", "pool-max-concurrency");
  bind("environment-form", "submit", async () => { await savePreferences(true); await refreshEnvironment(); });
  bind("detect-rimworld", "click", detectRimWorld);
  bind("save-preferences", "click", () => savePreferences(false));
  bind("auto-setup-slot", "click", autoSetupSlotFromGamePath);
  bind("wizard-auto-slot", "click", autoSetupSlotFromGamePath);
  bind("apply-execution-mode", "click", applyExecutionMode);
  bind("bind-storage", "click", bindStorageDirectory);
  bind("wizard-selftest", "click", () => { applyQuickMode("selftest"); return startCommand(runRequest()); });
  bind("refresh-pool", "click", refreshEnvironment);
  $("pool-slot-count").addEventListener("input", () => {
    const maxSlots = Math.max(1, Math.min(16, Number(value("pool-slot-count")) || 1));
    $("pool-max-concurrency").max = String(maxSlots);
    if (Number(value("pool-max-concurrency")) > maxSlots) $("pool-max-concurrency").value = String(maxSlots);
  });
  bind("pool-config-form", "submit", async () => {
    const slotCount = Number(value("pool-slot-count"));
    const maxConcurrency = Number(value("pool-max-concurrency"));
    const staleSlotRecovery = $("pool-stale-recovery") ? value("pool-stale-recovery") : "Manual";
    if (!Number.isInteger(slotCount) || slotCount < 1 || slotCount > 16) throw new Error("槽位上限必须为 1 至 16 的整数。");
    if (!Number.isInteger(maxConcurrency) || maxConcurrency < 1 || maxConcurrency > slotCount) throw new Error(`并发上限必须为 1 至 ${slotCount} 的整数。`);
    await startCommand({ kind: "pool", action: "Configure", slotCount, maxConcurrency, staleSlotRecovery });
  });
  bind("inspect-source", "click", () => startCommand({ kind: "pool", action: "InspectSource", rimWorldPath: value("rimworld-path") }));
  bind("profile-open-form", "submit", async () => { if (profileCanChange()) await openProfile(value("profile-path") || value("profile-select")); });
  bind("profile-open-external", "click", async () => { if (profileCanChange()) await openProfile(value("profile-path")); });
  $("profile-select").addEventListener("change", () => { if (value("profile-select")) $("profile-path").value = ""; });
  $("profile-path").addEventListener("input", () => { if (value("profile-path")) $("profile-select").value = ""; });
  bind("profile-create", "click", () => createProfile(false));
  bind("profile-copy", "click", () => createProfile(true));
  bind("profile-use", "click", () => {
    if (!state.profile) throw new Error("请先打开一个 Profile。");
    if (state.dirty) throw new Error("请先保存 Profile，再将其用于运行。");
    $("run-profile-path").value = state.profile.path;
    $("run-profile").value = "";
    location.hash = "runs";
    notify("当前 Profile 已填入运行参数。", "");
  });
  bind("profile-save", "click", saveProfile);
  bind("profile-preflight", "click", () => {
    if (state.dirty) throw new Error("请先保存更改，再检查当前 Profile 的前置依赖。");
    return startCommand({ kind: "prerequisites", profilePath: state.profile.path, rimWorldPath: value("rimworld-path") });
  });
  bind("mod-add-form", "submit", () => { addMod(value("mod-id")); $("mod-id").value = ""; });
  bind("mod-apply-bulk", "click", () => {
    if (!state.profile) throw new Error("请先打开一个 Profile。");
    const mods = lines("mod-bulk");
    if (mods.length > 1000 || mods.some((mod) => !/^[A-Za-z0-9][A-Za-z0-9._-]{0,255}$/.test(mod))) throw new Error("最多填写 1,000 个有效 packageId，每行一个；仅支持英文字母、数字、点、连字符或下划线，并以字母或数字开头。");
    if (new Set(mods.map((mod) => mod.toLowerCase())).size !== mods.length) throw new Error("MOD 列表包含重复的 packageId。");
    state.mods = mods; markDirty(); renderMods();
  });
  bind("scan-mods", "click", scanMods);
  $("probe-file-select").addEventListener("change", () => { captureProbe(); state.probeFile = value("probe-file-select"); renderProbeFiles(); });
  $("probe-content").addEventListener("input", () => { if (state.profile && state.probeFile) markDirty(); });
  for (const id of ["headless-content", "prerequisites-content"]) $(id).addEventListener("input", () => { if (state.profile) markDirty(); });
  bind("probe-new", "click", async () => {
    if (!state.profile) throw new Error("请先打开一个 Profile。");
    const raw = await askText("新建探针策略", "XML 文件名", "");
    if (!raw) return;
    const name = raw.endsWith(".xml") ? raw : raw + ".xml";
    if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\.xml$/.test(name) || name.toLowerCase() === "core.xml") throw new Error("策略名须以字母或数字开头，使用 1–64 位英文字母、数字、点、连字符或下划线；Core 为保留名称。");
    const file = "ProbePolicies/" + name;
    if ([...state.files.keys()].some((existing) => existing.toLowerCase() === file.toLowerCase())) throw new Error("当前 Profile 已有同名策略文件。");
    captureProbe(); state.files.set(file, `<ProbePolicy id="${name.slice(0, -4)}" version="1">\n  <!-- TODO 填写 Allow 规则 -->\n</ProbePolicy>\n`); markDirty(); renderProbeFiles(file);
  });
  bind("probe-remove", "click", () => { state.files.delete(state.probeFile); state.probeFile = ""; markDirty(); renderProbeFiles(); });
  for (const tab of document.querySelectorAll("[data-editor]")) tab.addEventListener("click", () => {
    for (const other of document.querySelectorAll("[data-editor]")) {
      const active = other === tab;
      other.classList.toggle("active", active); other.setAttribute("aria-selected", String(active));
      $("editor-" + other.dataset.editor).hidden = !active;
    }
  });
  $("text-dialog-form").addEventListener("submit", (event) => { event.preventDefault(); $("text-dialog").close("confirm"); });
  $("text-dialog-cancel").addEventListener("click", () => $("text-dialog").close("cancel"));
  for (const btn of document.querySelectorAll("[data-quick-mode]")) {
    btn.addEventListener("click", () => applyQuickMode(btn.dataset.quickMode));
  }
  $("run-kind").addEventListener("change", updateRunKind);
  $("run-all").addEventListener("change", updateRunKind);
  $("run-profile").addEventListener("input", () => { if (value("run-profile")) $("run-profile-path").value = ""; });
  $("run-profile-path").addEventListener("input", () => { if (value("run-profile-path")) $("run-profile").value = ""; });
  bind("run-preview", "click", () => previewCommand(runRequest()));
  bind("run-form", "submit", () => startCommand(runRequest()));
  bind("copy-command", "click", async () => {
    if (!state.command) throw new Error("请先预览命令。");
    await navigator.clipboard.writeText(state.command);
    notify("命令已复制。", "");
  });
  $("job-select").addEventListener("change", () => { state.selectedJob = value("job-select"); renderSelectedJob(); void pollJob(state.selectedJob).catch((error) => notify(errorMessage(error), "error")); });
  bind("job-cancel", "click", cancelJob);
  bind("refresh-runs", "click", refreshRuns);
  bind("evidence-run", "change", loadEvidence);
  bind("evidence-open", "click", showEvidence);
  bind("performance-compare", "click", comparePerformance);
  bind("refresh-templates", "click", refreshTemplates);
  bind("sp-refresh-player", "click", refreshSavePerfPlayerState);
  bind("sp-import-save-mods", "click", importSaveFileMods);
  bind("sp-import-mods", "click", importCurrentPlayerMods);
  $("sp-mod-filter").addEventListener("input", renderSavePerfMods);
  bind("sp-mod-expand", "click", () => { state.spModsExpanded = !state.spModsExpanded; renderSavePerfMods(); });
  bind("sp-mod-check-all", "click", () => { for (const m of state.spMods) m.checked = true; renderSavePerfMods(); });
  bind("sp-mod-uncheck-extra", "click", () => {
    for (const m of state.spMods) m.checked = /^(ludeon\.rimworld|brrainz\.harmony)/i.test(m.packageId);
    renderSavePerfMods();
  });
  bind("sp-form", "submit", startSavePerfCheck);
  bind("sp-job-cancel", "click", async () => {
    if (!state.spJobId) return;
    state.selectedJob = state.spJobId;
    await cancelJob();
  });
  bind("sp-load-report", "click", loadSavePerfReport);
  bind("sp-copy-md", "click", copySavePerfMarkdown);
  $("sp-ignore-vanilla").addEventListener("change", () => { if (state.spCurrentReport) renderSavePerfReportView(); });
  bind("plan-template-load", "click", loadSelectedTemplate);
  bind("plan-new-blank", "click", createBlankPlan);
  for (const topicBtn of document.querySelectorAll("[data-step-topic]")) {
    topicBtn.addEventListener("click", () => void busy(topicBtn, async () => {
      $("step-query").value = topicBtn.dataset.stepTopic;
      await runTool("find-step");
    }));
  }
  bind("plan-save-only", "click", () => saveCurrentPlan(false));
  bind("plan-save-and-run", "click", () => saveCurrentPlan(true));
  bind("builder-add-step", "click", promptAddStepToBuilder);
  bind("builder-sync-from-xml", "click", () => syncBuilderFromXml(false));
  bind("step-form", "submit", () => runTool("find-step"));
  bind("validate-form", "submit", () => runTool("validate"));
  $("validate-source").addEventListener("change", () => {
    const inline = value("validate-source") === "xml";
    $("validate-xml-panel").hidden = !inline;
    $("validate-path-label").hidden = inline;
    $("validate-path").disabled = inline;
    clearTimeout(state.validationTimer);
    state.validationPending = false;
    state.toolVersions.set("validate", (state.toolVersions.get("validate") || 0) + 1);
    $("validate-results").replaceChildren(node("div", "empty-state", inline ? "输入 XML 后将自动校验。" : "选择计划文件后点击校验。"));
    if (inline && value("validate-xml")) scheduleValidation();
  });
  $("validate-xml").addEventListener("input", () => {
    state.toolVersions.set("validate", (state.toolVersions.get("validate") || 0) + 1);
    $("validate-results").replaceChildren(node("div", "empty-state", "等待输入完成后校验…"));
    syncBuilderFromXml(true);
    scheduleValidation();
  });
}
async function refreshAll() {
  if (state.serverStopped) {
    notify("本地控制面板后台服务已停止；如需继续操作，请重新双击 start-panel.bat 启动。", "warning");
    return;
  }
  const results = await Promise.allSettled([refreshEnvironment(), refreshProfiles(), refreshJobs(), refreshRuns(), refreshTemplates(), refreshSavePerfPlayerState()]);
  if (state.lang === "en") applyLanguageToDom(document.body);
  const errors = results.filter((result) => result.status === "rejected").map((result) => errorMessage(result.reason));
  if (errors.length) notify(errors.join("\n"), "error");
}
async function initialize() {
  initTheme();
  initLanguage();
  setupEvents(); showPage(); updateRunKind();
  try {
    state.session = await api("/api/session");
    state.token = state.session.token;
    connectPresence();
    $("rimworld-path").value = state.session.rimWorldPath || "";
    await loadPreferences();
    await refreshAll();
    if (state.session.profilePath) {
      $("profile-path").value = state.session.profilePath;
      $("run-profile-path").value = state.session.profilePath;
      $("run-profile").value = "";
      await openProfile(state.session.profilePath);
    }
  } catch (error) {
    $("connection-light").className = "status-light disconnected";
    $("connection-label").textContent = "本地服务未连接";
    notify(errorMessage(error), "error");
  }
}
void initialize();
