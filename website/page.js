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
  const tokens = /"[^"]*"|\b(?:module|pure|contextual|using|entity|union|shape|error|const|example|reject|if|then|with|where|assert|verify|forall|return|type|check|rejects|transitions|on|init|never|ever|because|let|rounded|by|match|is)\b|\b[A-Z]\w*\b|\b\d+(?:\.\d+)?\b/g;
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

for (const block of document.querySelectorAll("[data-copy]")) {
  const code = block.querySelector("code");
  addCopyButton(block.querySelector(".toolbar"), code, block.dataset.copy);
  if (block.classList.contains("source")) renderCode(code, code.textContent, block.hasAttribute("data-corrected"));
}
root.classList.add("js");
