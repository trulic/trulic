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

function setupTabs(list, onChange) {
  const tabs = Array.from(list.querySelectorAll('[role="tab"]'));
  function activate(selected) {
    for (const tab of tabs) {
      const active = selected === tab;
      tab.setAttribute("aria-selected", String(active));
      tab.tabIndex = active ? 0 : -1;
      const panel = document.getElementById(tab.getAttribute("aria-controls"));
      panel.hidden = !active;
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
