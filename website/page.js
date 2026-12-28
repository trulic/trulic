const root = document.documentElement;
const theme = document.querySelector(".theme");
function setTheme(value) {
  if (value === "system") delete root.dataset.theme;
  else root.dataset.theme = value;
}
try {
  const saved = localStorage.getItem("trulic-theme");
  if (["light", "dark"].includes(saved)) theme.querySelector(`[value="${saved}"]`).checked = true;
} catch { /* Storage is optional for local previews. */ }
setTheme(theme.querySelector(":checked").value);
theme.addEventListener("change", event => {
  const value = event.target.value;
  setTheme(value);
  try {
    localStorage.setItem("trulic-theme", value);
  } catch { /* Keep the choice for this page. */ }
});

const menu = document.querySelector(".menu");
const nav = document.querySelector("nav");
function showMenu(open) {
  menu.setAttribute("aria-expanded", String(open));
  nav.classList.toggle("open", open);
}
menu.addEventListener("click", () => showMenu(!nav.classList.contains("open")));
nav.addEventListener("click", () => showMenu(false));
document.addEventListener("keydown", event => {
  if (event.key === "Escape" && nav.classList.contains("open")) {
    showMenu(false);
    menu.focus();
  }
});

function clone(id) {
  return document.getElementById(id).content.firstElementChild.cloneNode(true);
}

function highlight(row, line) {
  const tokens = /"[^"]*"|\b(?:module|pure|verify|forall|return|type|check|rejects|transitions|on|init|never|ever|because|let|rounded|by|match|is)\b|\b[A-Z]\w*\b|\b\d+(?:\.\d+)?\b/g;
  let start = 0;
  for (const match of line.matchAll(tokens)) {
    const token = match[0];
    const span = document.createElement("span");
    span.className = token.startsWith('"') ? "literal" :
      /^\d/.test(token) ? "number" : /^[A-Z]/.test(token) ? "type" : "keyword";
    span.textContent = token;
    row.append(line.slice(start, match.index), span);
    start = match.index + token.length;
  }
  row.append(line.slice(start));
}

function renderCode(code, text, fixed = false) {
  code.replaceChildren();
  for (const line of text.split("\n")) {
    const row = document.createElement("span");
    row.className = "row";
    if (fixed && line.trim() === document.getElementById("boundary-row").textContent) row.classList.add("added");
    highlight(row, line);
    code.append(row);
  }
}

function addCopyButton(toolbar, code, label) {
  const copy = clone("copy-button");
  copy.setAttribute("aria-label", label);
  copy.title = label;
  const status = copy.querySelector("span");
  const icon = copy.querySelector("use");
  let reset;
  copy.addEventListener("click", async () => {
    clearTimeout(reset);
    try {
      const rows = code.querySelectorAll(".row");
      const text = rows.length ? Array.from(rows, row => row.textContent).join("\n") : code.textContent;
      await navigator.clipboard.writeText(text);
      status.textContent = "Copied";
      icon.setAttribute("href", "#check");
    } catch {
      const range = document.createRange();
      range.selectNodeContents(code);
      const selection = window.getSelection();
      selection.removeAllRanges();
      selection.addRange(range);
      status.textContent = "Selected";
    }
    reset = setTimeout(() => {
      status.textContent = "";
      icon.setAttribute("href", "#copy");
    }, 2000);
  });
  toolbar.append(copy);
}

const trial = document.getElementById("trial-code");
const initialRule = trial.textContent;
const correctedRule = document.getElementById("corrected-sample").content.textContent;

for (const block of document.querySelectorAll(".source")) {
  const code = block.querySelector("code");
  const toolbar = clone("source-header");
  toolbar.querySelector(".filename").textContent = block.dataset.file;
  if (code === trial) toolbar.querySelector(".excerpt").remove();
  addCopyButton(toolbar, code, code === trial ? "Copy module" : "Copy excerpt");
  block.prepend(toolbar);
  renderCode(code, code.textContent);
}
for (const panel of document.querySelectorAll("[data-module]")) {
  const links = document.createElement("div");
  links.className = "caption resource-links";
  const source = document.createElement("a");
  source.textContent = "Download standalone module";
  source.download = "";
  source.href = "examples/" + panel.querySelector(".source").dataset.file;
  const docs = document.createElement("a");
  docs.textContent = "Open generated HTML";
  docs.href = panel.querySelector(".docs a").getAttribute("href");
  links.append(source, docs);
  panel.querySelector(".comparison").after(links);
}
for (const block of document.querySelectorAll(".paths pre")) {
  const code = block.querySelector("code");
  const prompt = block.classList.contains("prompt");
  const toolbar = document.createElement("div");
  toolbar.className = "toolbar";
  const starter = code.classList.contains("starter");
  toolbar.textContent = prompt ? "Agent prompt" : starter ? "Sample.trulic" : "Terminal";
  addCopyButton(toolbar, code, prompt ? "Copy prompt" : "Copy code");
  block.before(toolbar);
  if (starter) {
    renderCode(code, code.textContent);
  } else {
    const parts = code.textContent.split(/(--[a-z-]*)/g);
    code.replaceChildren(...parts.map(part => {
      if (!part.startsWith("--")) return part;
      const flag = document.createElement("span");
      flag.className = "flag";
      flag.textContent = part;
      return flag;
    }));
  }
}

function setupTabs(list, onChange) {
  const tabs = Array.from(list.querySelectorAll('[role="tab"]'));
  function activate(selected) {
    for (const tab of tabs) {
      const active = selected === tab;
      tab.setAttribute("aria-selected", String(active));
      tab.tabIndex = active ? 0 : -1;
      const panel = document.getElementById(tab.getAttribute("aria-controls"));
      panel.hidden = !active;
      // Mermaid measures its labels on load. A hidden panel has no dimensions.
      const diagram = panel.querySelector("iframe[data-diagram]");
      if (diagram && active && !diagram.hasAttribute("src")) diagram.src = diagram.dataset.diagram;
      if (diagram && !active) diagram.removeAttribute("src");
      panel.tabIndex = 0;
    }
    onChange?.(tabs.indexOf(selected));
  }
  tabs.forEach((tab, index) => {
    tab.addEventListener("click", () => activate(tab));
    tab.addEventListener("keydown", event => {
      const target = {
        ArrowLeft: tabs.at(index - 1),
        ArrowRight: tabs[(index + 1) % tabs.length],
        Home: tabs[0],
        End: tabs.at(-1),
      }[event.key];
      if (!target) return;
      event.preventDefault();
      activate(target);
      target.focus();
    });
  });
  activate(tabs[0]);
  return tabs;
}

for (const list of document.querySelectorAll(".tabs")) setupTabs(list);

const back = document.querySelector(".back");
const next = document.querySelector(".next");
const actions = ["See example results", "See coverage", "Find the missed case", "See the 20 kg fix", "Start over"];
const steps = setupTabs(document.querySelector(".steps"), index => {
  renderCode(trial, index === 4 ? correctedRule : initialRule, index === 4);
  back.disabled = index === 0;
  next.querySelector("span").textContent = actions[index];
});
function advance(offset) {
  const current = steps.findIndex(step => step.getAttribute("aria-selected") === "true");
  const step = steps[(current + offset) % steps.length];
  step.click();
  step.focus({ preventScroll: true });
  step.closest(".walk").scrollIntoView({ block: "nearest" });
}
back.addEventListener("click", () => advance(-1));
next.addEventListener("click", () => advance(1));
document.querySelector('#fix a').addEventListener("click", () => document.getElementById("html-tab").click());
root.classList.add("js");
