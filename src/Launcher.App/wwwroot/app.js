// MyLauncher 工作台页面。和程序之间只用 chrome.webview.postMessage 传 JSON，
// 程序那边的处理见 src/Launcher.App/Views/WorkbenchBridge.cs。
"use strict";

const host = window.chrome && window.chrome.webview;
const send = (msg) => host && host.postMessage(msg);

const state = {
  settings: { iconSize: 56, searchEngine: "bing", wallpaper: null, wallpaperDim: 0.2, hotkey: "Alt+Q", windowWidth: 960, windowHeight: 600 },
  groups: [],
  items: [],
  widgets: { anniversary: { title: "纪念日", date: "" }, todos: [] },
  currentGroup: null,
};
const itemById = new Map();

const $ = (id) => document.getElementById(id);
const el = (tag, cls, text) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
};
const svg = (markup, cls) => {
  const wrap = document.createElement("span");
  wrap.innerHTML = markup; // 只用于本文件里写死的图标
  const s = wrap.firstElementChild;
  if (cls) s.setAttribute("class", cls);
  return s;
};

// ---------- 图标 ----------

const GROUP_ICONS = {
  home: '<svg viewBox="0 0 24 24"><path d="M3 10.5 12 3l9 7.5"/><path d="M5 9.5V20h14V9.5"/><path d="M10 20v-6h4v6"/></svg>',
  ai: '<svg viewBox="0 0 24 24"><path d="M12 3l1.8 4.7L18.5 9.5l-4.7 1.8L12 16l-1.8-4.7L5.5 9.5l4.7-1.8Z"/><path d="M18.5 15l.8 2 2 .8-2 .8-.8 2-.8-2-2-.8 2-.8Z"/></svg>',
  work: '<svg viewBox="0 0 24 24"><rect x="3" y="7" width="18" height="13" rx="2.5"/><path d="M9 7V5.5A1.5 1.5 0 0 1 10.5 4h3A1.5 1.5 0 0 1 15 5.5V7"/><path d="M3 12.5h18"/></svg>',
  web: '<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M3 12h18"/><path d="M12 3c2.6 2.6 3.8 5.6 3.8 9s-1.2 6.4-3.8 9c-2.6-2.6-3.8-5.6-3.8-9S9.4 5.6 12 3Z"/></svg>',
  tools: '<svg viewBox="0 0 24 24"><path d="M14.7 6.3a4 4 0 0 0-5.4 5.2L3.5 17.3a1.8 1.8 0 0 0 2.6 2.6l5.8-5.8a4 4 0 0 0 5.2-5.4l-2.6 2.6-2.4-.4-.4-2.4Z"/></svg>',
  custom: '<svg viewBox="0 0 24 24"><path d="m12 3.5 2.6 5.3 5.9.9-4.3 4.1 1 5.8L12 16.9l-5.2 2.7 1-5.8-4.3-4.1 5.9-.9Z"/></svg>',
};
const DEFAULT_GROUP_ICON = '<svg viewBox="0 0 24 24"><rect x="4" y="4" width="7" height="7" rx="2"/><rect x="13" y="4" width="7" height="7" rx="2"/><rect x="4" y="13" width="7" height="7" rx="2"/><rect x="13" y="13" width="7" height="7" rx="2"/></svg>';
const PLUS_ICON = '<svg viewBox="0 0 24 24"><path d="M12 5v14M5 12h14"/></svg>';
const CHECK_ICON = '<svg viewBox="0 0 24 24"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>';

const ENGINES = {
  bing: { name: "必应", badge: "B" },
  baidu: { name: "百度", badge: "百" },
  google: { name: "Google", badge: "G" },
};

// 名字算出一个稳定的颜色，没有图标的条目用它做底色（只从几组好看的渐变里挑）
const PALETTE = [
  ["#5b8cff", "#3d5af1"], ["#7c6cff", "#5a3fd8"], ["#b06cff", "#8a3fd8"], ["#ff7aa8", "#e5487d"],
  ["#ff9a62", "#f06b3c"], ["#ffc24d", "#f29a1f"], ["#3ccf9a", "#14a37a"], ["#36c2d9", "#1592b8"],
  ["#6c8aa8", "#4a6582"], ["#f0708a", "#c94a6a"],
];
function colorFor(name) {
  let h = 0;
  for (const ch of name) h = (h * 31 + ch.codePointAt(0)) >>> 0;
  const [a, b] = PALETTE[h % PALETTE.length];
  return `linear-gradient(145deg, ${a}, ${b})`;
}

function firstChar(name) {
  const s = (name || "?").trim();
  const c = [...s][0] || "?";
  return /[a-z]/.test(c) ? c.toUpperCase() : c;
}

function letterIcon(ic, item) {
  ic.className = ic.className.replace(/\b(web|local|full)\b/g, "") + " letter";
  ic.textContent = firstChar(item.name);
  ic.style.background = colorFor(item.name);
}

function makeIcon(item, sizeClass) {
  const ic = el("div", "ic" + (sizeClass ? " " + sizeClass : ""));
  if (item.icon) {
    ic.classList.add(item.local ? "local" : "web");
    const img = new Image();
    img.decoding = "async";
    img.draggable = false;
    img.onload = () => {
      // apple-touch-icon 这类大图本身就是完整的圆角图标，铺满显示
      if (!item.local && img.naturalWidth >= 120) ic.classList.add("full");
    };
    img.onerror = () => { img.remove(); letterIcon(ic, item); };
    img.src = item.icon;
    ic.appendChild(img);
  } else {
    letterIcon(ic, item);
  }
  return ic;
}

// ---------- 分区栏 ----------

function renderGroups() {
  const box = $("sidebar");
  box.replaceChildren();
  state.groups.forEach((g, i) => {
    const b = el("button", "side-btn" + (g.id === state.currentGroup ? " active" : ""));
    b.dataset.name = `${g.name}  Ctrl+${i + 1}`;
    b.setAttribute("aria-label", g.name);
    b.appendChild(svg(GROUP_ICONS[g.id] || DEFAULT_GROUP_ICON));
    b.onclick = () => selectGroup(g.id);
    box.appendChild(b);
  });
}

function selectGroup(id) {
  if (!state.groups.some((g) => g.id === id)) id = state.groups[0] && state.groups[0].id;
  state.currentGroup = id;
  renderGroups();
  renderWidgets();
  renderGrid();
}

// ---------- 网格 ----------

function applyLayout() {
  const icon = Math.max(40, Math.min(72, state.settings.iconSize || 56));
  const root = document.documentElement.style;
  root.setProperty("--icon", icon + "px");
  root.setProperty("--cell-w", icon + 26 + "px");
  root.setProperty("--cell-h", icon + 30 + "px");
}

const isHome = () => state.groups.length > 0 && state.currentGroup === state.groups[0].id;

function renderWidgets() {
  const box = $("widgets");
  box.replaceChildren();
  box.classList.toggle("hidden", !isHome());
  if (!isHome()) return;
  box.append(clockWidget(), anniversaryWidget(), todoWidget());
  tickClock();
}

function renderGrid() {
  const grid = $("grid");
  grid.replaceChildren();
  const group = state.groups.find((g) => g.id === state.currentGroup);
  if (!group) return;
  for (const id of group.items) {
    const item = itemById.get(id);
    if (item) grid.appendChild(tile(item));
  }
  grid.appendChild(addTile());
}

function tile(item) {
  const t = el("div", "tile");
  t.tabIndex = 0;
  t.dataset.id = item.id;
  t.title = item.target ? `${item.name}\n${item.target}` : item.name;
  t.appendChild(makeIcon(item));
  t.appendChild(el("div", "label", item.name));
  if (item.api) t.appendChild(el("i", "api-dot"));
  t.onclick = () => launch(item.id);
  t.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); launch(item.id, e.ctrlKey); } };
  t.oncontextmenu = (e) => { e.preventDefault(); openItemMenu(item, e.clientX, e.clientY); };
  return t;
}

function addTile() {
  const t = el("div", "tile");
  t.tabIndex = 0;
  t.title = "添加快捷方式";
  const ic = el("div", "ic add");
  ic.appendChild(svg(PLUS_ICON));
  t.appendChild(ic);
  t.appendChild(el("div", "label", "添加"));
  t.onclick = () => openAddDialog();
  t.onkeydown = (e) => { if (e.key === "Enter") openAddDialog(); };
  return t;
}

function launch(id, admin = false) {
  closeMenus();
  send({ type: "launch", id, admin });
}

// ---------- 小组件：时钟 ----------

const WEEKDAYS = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];
let clockRefs = null;

function clockWidget() {
  const card = el("div", "card clock");
  const left = el("div");
  const time = el("div", "time");
  const date = el("div", "date");
  left.append(time, date);
  const face = '<svg viewBox="0 0 100 100"><circle class="face" cx="50" cy="50" r="46"/>' +
    Array.from({ length: 12 }, (_, i) => {
      const a = (i * Math.PI) / 6, r1 = i % 3 === 0 ? 33 : 37, r2 = 40;
      return `<line class="tick" x1="${50 + r1 * Math.sin(a)}" y1="${50 - r1 * Math.cos(a)}" x2="${50 + r2 * Math.sin(a)}" y2="${50 - r2 * Math.cos(a)}"/>`;
    }).join("") +
    '<line class="hand h" x1="50" y1="50" x2="50" y2="29"/><line class="hand m" x1="50" y1="50" x2="50" y2="19"/>' +
    '<line class="hand s" x1="50" y1="57" x2="50" y2="15"/><circle cx="50" cy="50" r="3.5" fill="#fff"/></svg>';
  const analog = svg(face);
  card.append(left, analog);
  const [h, m, sec] = analog.querySelectorAll(".hand");
  clockRefs = { time, date, h, m, s: sec };
  return card;
}

function tickClock() {
  if (!clockRefs || !clockRefs.time.isConnected) return;
  const now = new Date();
  const pad = (n) => String(n).padStart(2, "0");
  clockRefs.time.textContent = `${pad(now.getHours())}:${pad(now.getMinutes())}`;
  clockRefs.date.textContent = `${now.getMonth() + 1}月${now.getDate()}日 ${WEEKDAYS[now.getDay()]}`;
  const sec = now.getSeconds(), min = now.getMinutes() + sec / 60, hr = (now.getHours() % 12) + min / 60;
  clockRefs.h.setAttribute("transform", `rotate(${hr * 30} 50 50)`);
  clockRefs.m.setAttribute("transform", `rotate(${min * 6} 50 50)`);
  clockRefs.s.setAttribute("transform", `rotate(${sec * 6} 50 50)`);
}
setInterval(tickClock, 1000);

// ---------- 小组件：纪念日 ----------

function daysBetween(dateStr) {
  const [y, m, d] = (dateStr || "").split("-").map(Number);
  if (!y || !m || !d) return null;
  const start = new Date(y, m - 1, d);
  const today = new Date(); today.setHours(0, 0, 0, 0);
  return Math.round((today - start) / 86400000);
}

function anniversaryWidget() {
  const a = state.widgets.anniversary || (state.widgets.anniversary = { title: "纪念日", date: "" });
  const card = el("div", "card anniv");

  const show = () => {
    card.replaceChildren();
    const days = daysBetween(a.date);
    card.appendChild(el("div", "title", a.title || "纪念日"));
    const big = el("div", "days");
    if (days == null) {
      big.textContent = "设置日子";
      big.style.fontSize = "18px";
    } else {
      big.textContent = Math.abs(days).toLocaleString("zh-CN");
      big.appendChild(el("small", null, days >= 0 ? "天" : "天后"));
    }
    card.appendChild(big);
    card.appendChild(el("div", "since", a.date ? (days >= 0 ? `始于 ${formatDate(a.date)}` : `${formatDate(a.date)} 到来`) : "点这里填标题和日期"));
    card.title = "点击修改";
  };

  const edit = () => {
    card.onclick = null;
    card.replaceChildren();
    const box = el("div", "edit");
    const title = el("input"); title.value = a.title || ""; title.placeholder = "标题，例如：在一起";
    const date = el("input"); date.type = "date"; date.value = a.date || "";
    const row = el("div", "row");
    const cancel = el("button", "btn", "取消"), ok = el("button", "btn primary", "保存");
    row.append(cancel, ok);
    box.append(title, date, row);
    card.appendChild(box);
    title.focus();
    const done = (save) => {
      if (save) { a.title = title.value.trim() || "纪念日"; a.date = date.value; saveWidgets(); }
      show();
      setTimeout(() => (card.onclick = edit), 0);
    };
    ok.onclick = (e) => { e.stopPropagation(); done(true); };
    cancel.onclick = (e) => { e.stopPropagation(); done(false); };
    box.onkeydown = (e) => {
      if (e.key === "Enter") done(true);
      if (e.key === "Escape") { e.stopPropagation(); done(false); }
    };
  };

  show();
  card.onclick = edit;
  return card;
}

function formatDate(s) {
  const [y, m, d] = s.split("-").map(Number);
  return `${y}年${m}月${d}日`;
}

// ---------- 小组件：待办 ----------

function todoWidget() {
  if (!Array.isArray(state.widgets.todos)) state.widgets.todos = [];
  const todos = state.widgets.todos;
  const card = el("div", "card todo");

  const head = el("div", "head");
  const count = el("span");
  head.append(el("b", null, "待办"), count);
  const list = el("ul");
  const input = el("input");
  input.placeholder = "添加待办，回车保存";
  input.maxLength = 200;
  card.append(head, list, input);

  const render = () => {
    list.replaceChildren();
    const left = todos.filter((t) => !t.done).length;
    count.textContent = todos.length ? `剩 ${left} 项` : "";
    if (!todos.length) list.appendChild(el("div", "empty", "还没有待办"));
    // 没完成的排前面
    [...todos].sort((x, y) => Number(x.done) - Number(y.done)).forEach((t) => {
      const li = el("li", t.done ? "done" : "");
      const check = el("button", "check");
      check.appendChild(svg(CHECK_ICON));
      check.onclick = () => { t.done = !t.done; saveWidgets(); render(); };
      const del = el("button", "del", "×");
      del.title = "删除";
      del.onclick = () => { todos.splice(todos.indexOf(t), 1); saveWidgets(); render(); };
      li.append(check, el("span", "text", t.text), del);
      list.appendChild(li);
    });
  };

  input.onkeydown = (e) => {
    if (e.key === "Enter" && input.value.trim()) {
      todos.push({ id: "t" + Date.now().toString(36), text: input.value.trim(), done: false });
      input.value = "";
      saveWidgets();
      render();
    }
    if (e.key === "Escape") { input.blur(); e.stopPropagation(); }
  };

  render();
  return card;
}

let saveTimer = 0;
function saveWidgets() {
  clearTimeout(saveTimer);
  saveTimer = setTimeout(() => send({ type: "saveWidgets", data: state.widgets }), 300);
}

// ---------- 搜索 ----------

const searchInput = $("searchInput");
const results = $("results");
let matches = [];
let selIndex = 0;

function renderEngine() {
  const e = ENGINES[state.settings.searchEngine] || ENGINES.bing;
  const btn = $("engineBtn");
  btn.replaceChildren(el("span", `engine-badge engine-${state.settings.searchEngine}`, e.badge));
  searchInput.placeholder = `搜索快捷方式，或用${e.name}搜索`;
  $("hotkeyHint").textContent = state.settings.hotkey || "Alt+Q";
  $("engineSelect").value = state.settings.searchEngine;
}

function score(item, q) {
  const name = item.name.toLowerCase(), id = item.id.toLowerCase();
  let hostName = "";
  try { if (item.target && /^https?:/i.test(item.target)) hostName = new URL(item.target).hostname; } catch { /* 忽略 */ }
  if (name === q) return 100;
  if (name.startsWith(q)) return 80;
  if (id.startsWith(q)) return 70;
  if (name.includes(q)) return 60;
  if (id.includes(q) || hostName.includes(q)) return 40;
  return 0;
}

function updateResults() {
  const q = searchInput.value.trim().toLowerCase();
  if (!q) { results.classList.add("hidden"); matches = []; return; }
  matches = state.items
    .map((it) => ({ it, s: score(it, q) }))
    .filter((x) => x.s > 0)
    .sort((a, b) => b.s - a.s)
    .slice(0, 8)
    .map((x) => x.it);
  selIndex = 0;
  results.replaceChildren();

  matches.forEach((it, i) => {
    const r = el("div", "result" + (i === selIndex ? " sel" : ""));
    r.appendChild(makeIcon(it));
    r.appendChild(el("div", "name", it.name));
    const g = state.groups.find((x) => x.id === it.group);
    r.appendChild(el("div", "meta", g ? g.name : ""));
    r.onmousedown = (e) => { e.preventDefault(); launch(it.id); };
    results.appendChild(r);
  });

  const engine = ENGINES[state.settings.searchEngine] || ENGINES.bing;
  const web = el("div", "result web" + (matches.length === 0 ? " sel" : ""));
  const ic = el("div", "ic");
  ic.appendChild(el("span", `engine-badge engine-${state.settings.searchEngine}`, engine.badge));
  web.append(ic, el("div", "name", `用${engine.name}搜索“${searchInput.value.trim()}”`), el("div", "meta", "回车"));
  web.onmousedown = (e) => { e.preventDefault(); webSearch(); };
  results.appendChild(web);
  results.classList.remove("hidden");
}

function moveSelection(delta) {
  const rows = results.querySelectorAll(".result");
  if (!rows.length) return;
  selIndex = (selIndex + delta + rows.length) % rows.length;
  rows.forEach((r, i) => r.classList.toggle("sel", i === selIndex));
  rows[selIndex].scrollIntoView({ block: "nearest" });
}

function webSearch() {
  const q = searchInput.value.trim();
  if (q) send({ type: "search", query: q });
}

searchInput.addEventListener("input", updateResults);
searchInput.addEventListener("keydown", (e) => {
  if (e.key === "ArrowDown") { e.preventDefault(); moveSelection(1); }
  else if (e.key === "ArrowUp") { e.preventDefault(); moveSelection(-1); }
  else if (e.key === "Enter") {
    e.preventDefault();
    if (selIndex < matches.length) launch(matches[selIndex].id, e.ctrlKey);
    else webSearch();
  }
});
searchInput.addEventListener("blur", () => setTimeout(() => results.classList.add("hidden"), 120));
searchInput.addEventListener("focus", () => { if (searchInput.value.trim()) updateResults(); });

$("engineBtn").onclick = (e) => {
  e.stopPropagation();
  const menu = $("engineMenu");
  menu.replaceChildren();
  for (const [key, val] of Object.entries(ENGINES)) {
    const b = el("button");
    b.append(el("span", `engine-badge engine-${key}`, val.badge), el("span", null, val.name));
    b.onclick = () => { menu.classList.add("hidden"); send({ type: "updateSettings", searchEngine: key }); };
    menu.appendChild(b);
  }
  menu.classList.toggle("hidden");
};

// ---------- 右键菜单 ----------

function openItemMenu(item, x, y) {
  const menu = $("contextMenu");
  menu.replaceChildren();
  const add = (text, fn, cls) => {
    const b = el("button", cls, text);
    b.onclick = (e) => { e.stopPropagation(); fn(b); };
    menu.appendChild(b);
    return b;
  };
  add("打开", () => launch(item.id));
  if (item.type === "app") add("以管理员身份运行", () => launch(item.id, true));
  if (item.local) add("打开所在位置", () => { closeMenus(); send({ type: "openLocation", id: item.id }); });
  menu.appendChild(el("hr"));
  add("删除", (b) => {
    // 点两次才删，防止误点
    if (b.dataset.confirm) { closeMenus(); send({ type: "deleteItem", id: item.id }); }
    else { b.dataset.confirm = "1"; b.textContent = "再点一次确认删除"; }
  }, "danger");

  menu.classList.remove("hidden");
  const r = menu.getBoundingClientRect();
  menu.style.left = Math.min(x, window.innerWidth - r.width - 8) + "px";
  menu.style.top = Math.min(y, window.innerHeight - r.height - 8) + "px";
}

function closeMenus() {
  $("contextMenu").classList.add("hidden");
  $("engineMenu").classList.add("hidden");
}
document.addEventListener("click", closeMenus);
document.addEventListener("contextmenu", (e) => e.preventDefault());

// ---------- 添加快捷方式 ----------

function openAddDialog(target = "") {
  closeMenus();
  const sel = $("addGroup");
  sel.replaceChildren();
  for (const g of state.groups) {
    const o = el("option", null, g.name);
    o.value = g.id;
    sel.appendChild(o);
  }
  sel.value = state.currentGroup;
  $("addTarget").value = target;
  $("addName").value = "";
  $("addDialog").classList.remove("hidden");
  $("addTarget").focus();
}
const closeAddDialog = () => $("addDialog").classList.add("hidden");

$("addCancel").onclick = closeAddDialog;
$("addBrowse").onclick = () => send({ type: "pickFile" });
$("addOk").onclick = () => {
  const target = $("addTarget").value.trim();
  if (!target) { $("addTarget").focus(); return; }
  send({ type: "addItem", target, name: $("addName").value.trim(), group: $("addGroup").value });
  closeAddDialog();
};
$("addDialog").addEventListener("keydown", (e) => {
  if (e.key === "Enter" && e.target.tagName !== "SELECT") $("addOk").click();
});
$("addDialog").addEventListener("mousedown", (e) => { if (e.target === $("addDialog")) closeAddDialog(); });

// 拖进来的文件或网址直接添加到当前分区
let dropHint = null;
document.addEventListener("dragover", (e) => {
  e.preventDefault();
  if (!dropHint) {
    dropHint = el("div", null, "松开即可添加到当前分区");
    dropHint.id = "dropHint";
    document.body.appendChild(dropHint);
  }
});
document.addEventListener("dragleave", (e) => {
  if (e.relatedTarget == null && dropHint) { dropHint.remove(); dropHint = null; }
});
document.addEventListener("drop", (e) => {
  e.preventDefault();
  if (dropHint) { dropHint.remove(); dropHint = null; }
  const files = e.dataTransfer && e.dataTransfer.files;
  if (files && files.length && host && host.postMessageWithAdditionalObjects) {
    host.postMessageWithAdditionalObjects({ type: "dropFiles", group: state.currentGroup }, files);
    return;
  }
  const url = (e.dataTransfer.getData("text/uri-list") || e.dataTransfer.getData("text/plain") || "").split("\n")[0].trim();
  if (/^https?:\/\//i.test(url)) send({ type: "addItem", target: url, name: "", group: state.currentGroup });
});

// ---------- 设置 ----------

const settingsPanel = $("settings");
$("settingsBtn").onclick = (e) => { e.stopPropagation(); settingsPanel.classList.toggle("hidden"); };
$("settingsClose").onclick = () => settingsPanel.classList.add("hidden");
$("pickWallpaper").onclick = () => send({ type: "pickWallpaper" });
$("clearWallpaper").onclick = () => send({ type: "clearWallpaper" });
$("openConfig").onclick = () => send({ type: "openConfig" });
$("engineSelect").onchange = (e) => send({ type: "updateSettings", searchEngine: e.target.value });
let dimTimer = 0;
$("dimRange").oninput = (e) => {
  $("dim").style.opacity = e.target.value; // 先在页面上预览
  clearTimeout(dimTimer);
  dimTimer = setTimeout(() => send({ type: "updateSettings", wallpaperDim: Number(e.target.value) }), 400);
};
const setSize = (w, h) => send({ type: "updateSettings", windowWidth: w, windowHeight: h });
for (const b of $("sizeSeg").querySelectorAll("button"))
  b.onclick = () => setSize(Number(b.dataset.w), Number(b.dataset.h));
$("sizeApply").onclick = () => setSize(Number($("winW").value), Number($("winH").value));
document.addEventListener("mousedown", (e) => {
  if (!settingsPanel.classList.contains("hidden") && !settingsPanel.contains(e.target) && !$("settingsBtn").contains(e.target))
    settingsPanel.classList.add("hidden");
});

function renderSettings() {
  const s = state.settings;
  $("dimRange").value = s.wallpaperDim;
  $("winW").value = s.windowWidth;
  $("winH").value = s.windowHeight;
  for (const b of $("sizeSeg").querySelectorAll("button"))
    b.classList.toggle("on", Number(b.dataset.w) === s.windowWidth && Number(b.dataset.h) === s.windowHeight);
  $("settingsHint").textContent =
    `${s.hotkey} 呼出或收起，Ctrl+1 到 Ctrl+${Math.min(9, state.groups.length)} 切换分区，直接打字就是搜索。` +
    "分区和热键在 config.json 里改，保存后自动生效。";
}

// ---------- 背景 ----------

function renderBackground() {
  const bg = $("bg");
  if (state.settings.wallpaper) {
    // 先加载好再换，避免闪一下
    const img = new Image();
    img.onload = () => {
      bg.style.setProperty("--wallpaper", `url("${state.settings.wallpaper.replace(/"/g, "%22")}")`);
      bg.classList.add("has-image");
    };
    img.onerror = () => { bg.classList.remove("has-image"); toast("壁纸加载失败，先用默认背景", true); };
    img.src = state.settings.wallpaper;
  } else {
    bg.classList.remove("has-image");
  }
  $("dim").style.opacity = state.settings.wallpaperDim;
}

// ---------- 提示 ----------

let toastTimer = 0;
function toast(message, error = false) {
  const t = $("toast");
  t.textContent = message;
  t.classList.toggle("error", !!error);
  t.classList.remove("hidden");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.add("hidden"), error ? 5000 : 2500);
}

// ---------- 键盘 ----------

document.addEventListener("keydown", (e) => {
  if (e.key === "Escape") {
    e.preventDefault();
    if (!$("contextMenu").classList.contains("hidden") || !$("engineMenu").classList.contains("hidden")) return closeMenus();
    if (!$("addDialog").classList.contains("hidden")) return closeAddDialog();
    if (!$("settings").classList.contains("hidden")) return $("settings").classList.add("hidden");
    if (searchInput.value) { searchInput.value = ""; updateResults(); return; }
    return send({ type: "hide" });
  }

  if (e.ctrlKey && !e.altKey && /^[1-9]$/.test(e.key)) {
    const g = state.groups[Number(e.key) - 1];
    if (g) { e.preventDefault(); selectGroup(g.id); }
    return;
  }

  // 没在输入框里时直接打字就跳到搜索框
  const typing = ["INPUT", "SELECT", "TEXTAREA"].includes(document.activeElement && document.activeElement.tagName);
  if (!typing && !e.ctrlKey && !e.altKey && !e.metaKey && e.key.length === 1 && e.key !== " ") {
    searchInput.focus();
  }
});

window.addEventListener("resize", applyLayout);

// ---------- 和程序通信 ----------

function applyState(msg) {
  state.settings = Object.assign(state.settings, msg.settings || {});
  state.groups = msg.groups || [];
  state.items = msg.items || [];
  state.widgets = msg.widgets && typeof msg.widgets === "object" ? msg.widgets : state.widgets;
  itemById.clear();
  for (const it of state.items) itemById.set(it.id, it);
  if (!state.groups.some((g) => g.id === state.currentGroup)) state.currentGroup = state.groups[0] && state.groups[0].id;

  applyLayout();
  renderBackground();
  renderEngine();
  renderSettings();
  renderGroups();
  renderWidgets();
  renderGrid();
  if (msg.warnings && msg.warnings.length) toast(msg.warnings.join("；"), true);
}

if (host) {
  host.addEventListener("message", (e) => {
    const msg = e.data;
    switch (msg && msg.type) {
      case "state": applyState(msg); break;
      case "shown": {
        const app = $("app");
        app.classList.remove("enter");
        void app.offsetWidth; // 重新触发动画
        app.classList.add("enter");
        if (msg.group) selectGroup(msg.group);
        tickClock();
        searchInput.focus();
        searchInput.select();
        break;
      }
      case "hidden":
        closeMenus();
        closeAddDialog();
        $("settings").classList.add("hidden");
        searchInput.value = "";
        results.classList.add("hidden");
        break;
      case "icon": {
        const it = itemById.get(msg.id);
        if (it) {
          it.icon = msg.url;
          const t = document.querySelector(`.tile[data-id="${CSS.escape(msg.id)}"]`);
          if (t) t.replaceChild(makeIcon(it), t.querySelector(".ic"));
        }
        break;
      }
      case "filePicked":
        $("addTarget").value = msg.path || "";
        if (!$("addName").value) $("addName").focus();
        break;
      case "toast": toast(msg.message, msg.error); break;
    }
  });
  send({ type: "ready" });
} else {
  // 直接用浏览器打开 index.html 时（调样式、截图用），放一些假数据
  const dot = (color, shape) =>
    "data:image/svg+xml," + encodeURIComponent(
      `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">${shape.replace(/C/g, color)}</svg>`);
  const demoIcons = [
    dot("#10a37f", '<circle cx="32" cy="32" r="26" fill="C"/><path d="M20 32h24M32 20v24" stroke="#fff" stroke-width="6" stroke-linecap="round"/>'),
    dot("#d97757", '<path d="M32 6l6 20 20 6-20 6-6 20-6-20-20-6 20-6z" fill="C"/>'),
    dot("#4d6bfe", '<path d="M8 40c10-20 38-26 48-10-6-2-12 2-14 8-8 0-14 8-34 2z" fill="C"/>'),
    dot("#24292f", '<circle cx="32" cy="32" r="26" fill="C"/><circle cx="32" cy="30" r="10" fill="#fff"/>'),
    dot("#fb7299", '<rect x="8" y="16" width="48" height="34" rx="9" fill="C"/><rect x="20" y="28" width="6" height="8" rx="3" fill="#fff"/><rect x="38" y="28" width="6" height="8" rx="3" fill="#fff"/>'),
    dot("#0084ff", '<rect x="10" y="10" width="44" height="44" rx="10" fill="C"/><path d="M22 22h20M32 22v22" stroke="#fff" stroke-width="5"/>'),
  ];
  const names = [
    ["chatgpt", "ChatGPT", "ai-web", 0], ["claude", "Claude", "ai-web", 1], ["deepseek", "DeepSeek", "ai-web", 2],
    ["kimi", "Kimi", "ai-web"], ["doubao", "豆包", "ai-web"], ["gemini", "Gemini", "ai-web"],
    ["github", "GitHub", "url", 3], ["bili", "哔哩哔哩", "url", 4], ["zhihu", "知乎", "url", 5],
    ["juejin", "掘金", "url"], ["csdn", "CSDN", "url"], ["boss", "Boss直聘", "url"],
    ["vscode", "VS Code", "app"], ["wechat", "微信", "app"], ["snipaste", "Snipaste", "app"],
    ["idea", "IntelliJ IDEA", "app"], ["obsidian", "Obsidian", "app"], ["zotero", "Zotero", "app"],
    ["downloads", "下载", "folder"], ["notepad", "记事本", "app"], ["calc", "计算器", "app"],
    ["mail163", "163邮箱", "url"], ["qqmail", "QQ邮箱", "url"], ["leetcode", "力扣", "url"],
  ];
  const items = names.map(([id, name, type, icon]) => ({
    id, name, type, local: ["app", "folder", "file"].includes(type),
    target: type === "url" || type === "ai-web" ? `https://${id}.example.com` : `D:\\Apps\\${name}.exe`,
    icon: icon != null ? demoIcons[icon] : null,
  }));
  const groupOf = (t) => (t === "ai-web" ? "ai" : t === "url" ? "web" : "tools");
  items.forEach((it) => (it.group = groupOf(it.type)));
  applyState({
    settings: { wallpaperDim: 0.15 },
    groups: [
      { id: "home", name: "首页常用", items: items.map((i) => i.id) },
      { id: "ai", name: "AI 专区", items: items.filter((i) => i.group === "ai").map((i) => i.id) },
      { id: "work", name: "工作专区", items: ["vscode", "idea", "github", "boss"] },
      { id: "web", name: "网页专区", items: items.filter((i) => i.group === "web").map((i) => i.id) },
      { id: "tools", name: "工具专区", items: items.filter((i) => i.group === "tools").map((i) => i.id) },
      { id: "custom", name: "自定义专区", items: [] },
    ],
    items,
    widgets: {
      anniversary: { title: "在一起", date: "2023-05-20" },
      todos: [
        { id: "1", text: "写周报", done: false },
        { id: "2", text: "回复邮件", done: false },
        { id: "3", text: "整理桌面图标", done: true },
      ],
    },
  });
  if (location.hash === "#search") { searchInput.value = "c"; updateResults(); }
  if (location.hash === "#settings") $("settings").classList.remove("hidden");
  if (location.hash.startsWith("#group-")) selectGroup(location.hash.slice(7));
}
