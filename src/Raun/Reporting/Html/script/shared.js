    "use strict";
    // explicit theme override for deterministic screenshots
    (function(){
      const p = new URLSearchParams(location.search).get("theme");
      if (p === "dark" || p === "light") document.documentElement.dataset.theme = p;
    })();

    const model = JSON.parse(document.getElementById("model").textContent);

    const esc = (x) => String(x == null ? "" : x).replaceAll("&", "&amp;").replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;").replaceAll('"', "&quot;").replaceAll("'", "&#39;");
    const el = (tag, cls) => { const e = document.createElement(tag); if (cls) e.className = cls; return e; };

    // milliseconds to one decimal: the timings are measured, not exact, and more digits are noise
    function fmtMs(ms){ return Number(ms).toFixed(1) + " ms"; }
    function fmtDur(ms){
      if (ms >= 1000) return (ms / 1000).toFixed(2) + " s";
      return fmtMs(ms);
    }
    // ---- compact run summary ---------------------------------------------
    document.getElementById("run-summary").replaceWith(buildRunHeader(model));

    // a run whose host was terminated: say so above everything, the results below are partial
    if (model.aborted){
      const notice = el("div", "run-aborted");
      notice.setAttribute("role", "alert");
      notice.textContent = "This run did not finish. " + model.aborted + " The results below are what had been reported until then.";
      document.querySelector(".appbar").after(notice);
    }

    // what went wrong outside the scenarios, and scenarios the run never reached
    const runProblems = [...(model.faults || []), ...(model.notRun ? [model.notRun] : [])];
    for (const problem of runProblems.reverse()){
      const notice = el("div", "run-aborted run-problem");
      notice.setAttribute("role", "alert");
      notice.textContent = problem;
      document.querySelector(".appbar").after(notice);
    }

    // ---- resource colours: the eight categorical slots (--cat-1..8, stepped per theme in CSS) ----
    // Type and key labels use separate categorical slots; matrix identities get their own palette.
    const CAT_SLOTS = 8;
    const KEY_SLOTS = 7; // keys hash into slots 1..7 only
    const catVar = (i) => "var(--cat-" + ((i % CAT_SLOTS) + 1) + ")";
    const typeSlotMap = new Map();
    for (const sc of model.scenarios)
      for (const r of sc.resources)
        if (!typeSlotMap.has(r.type)) typeSlotMap.set(r.type, typeSlotMap.size);
    const hashOf = (k) => { let h = 0; for (let i = 0; i < (k || "").length; i++) h = (h * 31 + k.charCodeAt(i)) >>> 0; return h; };
    function typeSlot(t){
      if (!typeSlotMap.has(t)) typeSlotMap.set(t, typeSlotMap.size);
      return typeSlotMap.get(t) % CAT_SLOTS;
    }
    function typeColor(t){ return catVar(typeSlot(t)); }
    // ---- scenarios --------------------------------------------------------
    // '[resource] {Verb} {Type}:{key}' log lines, optionally timer-stamped ('+0.320s ')
    const RESOURCE_LINE = /^(\+[\d.]+s )?\[resource\] (\w+) ([^:\s]+):(.*)$/;
    const report = document.getElementById("report");
    let reportApp = null;
    let messageInspectorSequence = 0;
    let stepDetailSequence = 0;
    // Remember scenario expansion while the user switches views. Failed scenarios start open.
    const expandedFor = new Map();
    const isExpanded = (sc) => expandedFor.has(sc.scenarioId) ? expandedFor.get(sc.scenarioId) : sc.status === "failed";
    // Viewer layout choices (timing shown, resource lanes collapsed), shared by every scenario and
    // remembered in this browser. Storage can be missing or blocked: the defaults still render.
    const VIEW_PREFS_KEY="raun.report.view";
    const viewPrefs={timing:true,lanesCollapsed:false};
    try{Object.assign(viewPrefs,JSON.parse(localStorage.getItem(VIEW_PREFS_KEY) || "{}"));}catch{}
    document.documentElement.classList.toggle("timing-off",!viewPrefs.timing);
    function setViewPrefs(next){
      Object.assign(viewPrefs,next);
      try{localStorage.setItem(VIEW_PREFS_KEY,JSON.stringify(viewPrefs));}catch{}
      document.documentElement.classList.toggle("timing-off",!viewPrefs.timing);
      document.dispatchEvent(new Event("raun-view"));
    }
    // A control inside the card heading: acts on its own, never expands or collapses the scenario.
    function cardTool(card,cls,svgPath,onClick){
      const button=el("button","card-tool "+cls);button.type="button";
      button.innerHTML='<svg width="16" height="12" viewBox="0 0 16 12" aria-hidden="true">'+svgPath+'</svg>';
      button.addEventListener("click",event=>{event.stopPropagation();onClick();});
      button.addEventListener("keydown",event=>{if(event.key==="Enter" || event.key===" ")event.stopPropagation();});
      const head=card.querySelector(".card-head");
      let tools=head.querySelector(".card-tools");
      if(!tools){tools=el("span","card-tools");head.insertBefore(tools,head.querySelector(".dur"));}
      tools.appendChild(button);
      return button;
    }
    // Listen for view changes while the node is on the page; a re-rendered report drops the old one.
    function onViewChange(node,update){
      const listener=()=>{if(node.isConnected)update();else document.removeEventListener("raun-view",listener);};
      document.addEventListener("raun-view",listener);
    }
    function setExpanded(sc, on){
      expandedFor.set(sc.scenarioId, on);
      const card = report.querySelector('.card[data-scenario="' + CSS.escape(sc.scenarioId) + '"]');
      if (card) transitionScenario(card,on);
      return card;
    }

    // "Ns.Class.Method" -> "Method": the row shows the short name, the expanded card the full one
    const shortName = (cls) => !cls ? "" : cls.slice(cls.lastIndexOf(".") + 1);

    // Group consecutive scenarios by class without changing their registration order.
    // The label is the class's [DisplayName] when it has one, else the class name.
    function groupByClass(scenarios){
      const groups = [];
      for (const sc of scenarios){
        const type = sc.methodName.slice(0, sc.methodName.lastIndexOf("."));
        let group = groups[groups.length - 1];
        if (!group || group.type !== type){
          group = { type, label: sc.classDisplayName || shortName(type), scenarios: [] };
          groups.push(group);
        }
        group.scenarios.push(sc);
      }
      return groups;
    }

    function stepNotesHtml(notes,messages,sc){
      const values=messages && messages.length ? messages : notes;
      if (!values || !values.length) return "";
      return '<div class="step-notes">' + values.map(note=>'<p class="step-note">' +
        (typeof note === "string" ? esc(note) : messageHtml(note,sc)) + '</p>').join("") + '</div>';
    }

