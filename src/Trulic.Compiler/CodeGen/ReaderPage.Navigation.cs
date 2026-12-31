namespace Trulic.Compiler.CodeGen;

internal sealed partial class ReaderPage
{
    internal const string HistoryStyles = """
        .journey [hidden] { display: none !important; }
        .journey-view { display: grid; grid-template-columns: minmax(0, 3fr) minmax(280px, 2fr); gap: 16px; align-items: start; }
        .journey-view pre.mermaid { overflow: auto; margin: 0; }
        .journey-view svg { min-width: 500px; }
        .journey-view svg [data-arrow], .journey-view svg [data-entry] { cursor: pointer; pointer-events: auto; }
        .journey-view path[data-arrow] { pointer-events: stroke; }
        .journey-view [data-arrow]:focus-visible, .journey-view [data-entry]:focus-visible, .journey button:focus-visible { outline: 3px solid var(--link); outline-offset: 3px; }
        .journey [data-verdict=failed] { color: var(--bad); }
        .journey [data-verdict=verified] { color: var(--ok); }
        .journey-view svg path[data-verdict] { stroke: currentColor !important; }
        .journey-view svg path.chosen, .journey-view svg .current-state .label-container { stroke: var(--link) !important; stroke-width: 4px !important; }
        .journey-view svg g.chosen span { text-decoration: underline; font-weight: bold; }
        .journey table { width: 100%; }
        .journey caption { text-align: left; font-weight: bold; margin-top: 12px; }
        .journey button { background: transparent; color: var(--link); border: 1px solid currentColor; padding: 5px 9px; border-radius: 6px; cursor: pointer; font: inherit; }
        .journey button:disabled { opacity: .5; cursor: default; }
        .journey [aria-pressed=true] { font-weight: bold; text-decoration: underline; }
        .inspect-route { border-left: 3px solid var(--line); padding-left: 14px; font-size: 15px; overflow-wrap: anywhere; }
        .inspect-route p { margin: 6px 0; }
        .inspect-route h5 { margin: 0 0 6px; font-size: 16px; }
        .inspect-route select { max-width: 100%; font: inherit; margin: 10px 0; }
        .walk-controls { display: flex; gap: 6px; flex-wrap: wrap; }
        .walk [data-failure] { border-left: 3px solid var(--bad-mid); padding-left: 8px; }
        @media (max-width: 1100px) { .journey-view { grid-template-columns: minmax(0, 1fr); } }
        """;

    internal const string HistoryScript = """
        document.querySelectorAll(".journey").forEach(function (view) {
          const one = selector => view.querySelector(selector);
          const all = selector => Array.from(view.querySelectorAll(selector));
          const pick = one("select");
          const walk = one(".walk");
          const panel = one(".inspect-route");
          const arrows = all("[data-route]");
          const histories = all("[data-history]");
          let active = [], state = "", index = 0, current;

          // A label can add a remark to the name of its state.
          const stateOf = node => node.textContent.trim().split(" · ")[0];

          function mark() {
            arrows.forEach(b => b.setAttribute("aria-pressed", active.includes(b.dataset.route)));
            all("[data-arrow]").forEach(node => {
              const chosen = active.includes(node.dataset.arrow);
              node.classList.toggle("chosen", chosen);
              if (node.hasAttribute("role")) node.setAttribute("aria-pressed", chosen);
            });
            all("g.node").forEach(node => node.classList.toggle("current-state", !!state && stateOf(node) === state));
          }
          function details(key) {
            all("[data-detail]").forEach(section => section.hidden = section.dataset.detail !== key);
            if (one(".choose-route")) one(".choose-route").hidden = key !== undefined || !!current;
          }
          function show(n, preferred) {
            const steps = current.querySelectorAll("[data-step]");
            index = n;
            steps.forEach((item, i) => item.hidden = i !== index);
            const step = steps[index];
            state = step.dataset.state;
            active = step.dataset.routes.split(" ").filter(Boolean);
            details(active.includes(preferred) ? preferred : active[0]);
            one("[data-prev]").disabled = index === 0;
            one("[data-next]").disabled = index === steps.length - 1;
            one("[data-first]").hidden = !current.querySelector("[data-failure]");
            mark();
          }
          function openHistory(key, n, preferred) {
            pick.value = key;
            current = histories[key];
            histories.forEach(item => item.hidden = item !== current);
            walk.hidden = !current;
            if (current) show(n, preferred);
            else { state = ""; active = []; details(); mark(); }
          }
          function reveal() {
            const heading = one(".walk:not([hidden]) [data-history]:not([hidden]) [data-step]:not([hidden]) strong") || one("[data-detail]:not([hidden]) h5");
            if (heading) {
              heading.tabIndex = -1;
              heading.focus({preventScroll:true});
              panel.scrollIntoView({block:"nearest"});
            }
          }
          function firstFailure(history) {
            return Array.from(history.querySelectorAll("[data-step]")).findIndex(step => step.hasAttribute("data-failure"));
          }
          function select(key) {
            const detail = one('[data-detail="' + key + '"]');
            const failure = detail.querySelector("[data-failed]");
            if (failure) {
              openHistory(failure.dataset.open, firstFailure(histories[failure.dataset.open]), key);
            } else {
              if (pick) openHistory("", 0);
              details(key);
              active = [key];
              state = "";
              mark();
            }
            reveal();
          }
          arrows.forEach(button => button.addEventListener("click", () => select(button.dataset.route)));
          if (pick) {
            pick.addEventListener("change", () => openHistory(pick.value, 0));
            all("[data-open]").forEach(b => b.addEventListener("click", () => {
              openHistory(b.dataset.open, Number(b.dataset.at) - 1, b.closest("[data-detail]")?.dataset.detail);
              reveal();
            }));
            one("[data-prev]").addEventListener("click", () => show(index - 1));
            one("[data-next]").addEventListener("click", () => show(index + 1));
            one("[data-first]").addEventListener("click", () => show(firstFailure(current)));
          }
          all("pre.mermaid").forEach(connectDiagram);
          function connectDiagram(diagram) {
            function connect() {
              const svg = diagram.querySelector(":scope > svg");
              if (!svg || !svg.querySelector("g.edgeLabel")) return;
              observer.disconnect();
              svg.setAttribute("role", "group");
              svg.setAttribute("aria-label", "State transitions");
              arrows.forEach(button => {
                const key = button.dataset.route;
                const path = svg.querySelector('path[data-id="route' + key + '"]');
                const label = svg.querySelector('g.label[data-id="route' + key + '"]')?.closest("g.edgeLabel");
                if (!path || !label) return;
                const bend = svg.querySelector('path[data-id="bend' + key + '"]');
                [path,label,bend].filter(Boolean).forEach(node => {
                  if (button.dataset.verdict) node.dataset.verdict = button.dataset.verdict;
                  node.dataset.arrow = key;
                  node.addEventListener("click", () => select(key));
                });
                label.setAttribute("role", "button");
                label.setAttribute("tabindex", "0");
                label.setAttribute("aria-label", button.getAttribute("aria-label") + " · " + button.closest("tr").lastElementChild.textContent);
                label.addEventListener("keydown", event => {
                  if (event.key === "Enter" || event.key === " ") {
                    event.preventDefault();
                    select(key);
                  }
                });
              });
              all("[data-reached]").forEach(button => {
                const node = Array.from(svg.querySelectorAll("g.node")).find(n => stateOf(n) === button.dataset.reached);
                if (!node) return;
                node.dataset.entry = "";
                node.setAttribute("role", "button");
                node.setAttribute("tabindex", "0");
                node.setAttribute("aria-label", "How " + button.dataset.reached + " occurs");
                node.addEventListener("click", () => button.click());
                node.addEventListener("keydown", event => {
                  if (event.key === "Enter" || event.key === " ") {
                    event.preventDefault();
                    button.click();
                  }
                });
              });
              mark();
            }
            const observer = new MutationObserver(connect);
            observer.observe(diagram, {childList:true, subtree:true});
            connect();
          }
        });
        """;
}
