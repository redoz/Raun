// Builds the page. Loaded last, and the only file that does anything while it loads.

// explicit theme override for deterministic screenshots
(function(){
  const p = new URLSearchParams(location.search).get("theme");
  if (p === "dark" || p === "light") document.documentElement.dataset.theme = p;
})();

const model = JSON.parse(document.getElementById("model").textContent);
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

// resource types take their colours in the order the run lists them
for (const sc of model.scenarios)
  for (const r of sc.resources)
    if (!typeSlotMap.has(r.type)) typeSlotMap.set(r.type, typeSlotMap.size);

const report = document.getElementById("report");
let reportApp = null;
try{Object.assign(viewPrefs,JSON.parse(localStorage.getItem(VIEW_PREFS_KEY) || "{}"));}catch{}
document.documentElement.classList.toggle("timing-off",!viewPrefs.timing);

function renderAll(){
  if(reportApp)return;
  for(const tag of new URLSearchParams(location.search).getAll("tag"))selectedTags.add(tag);
  const views=[{key:"tests",label:"Scenarios",build:()=>buildTestsReport(model,sc=>renderScenario(sc))}];
  if(model.coverage)views.push({key:"coverage",label:"Coverage",build:()=>buildCoverageReport(model.coverage)});
  reportApp=buildReportViews(views,document.getElementById("report-tabs"),key=>{document.body.dataset.reportView=key;},"tests");
  report.replaceChildren(reportApp);
}
renderAll();

function followCoverageLink(){
  const prefix="#coverage/assembly/";
  let assembly=null;
  if(location.hash.startsWith(prefix)){
    try{assembly=decodeURIComponent(location.hash.slice(prefix.length));}catch{return;}
  }else if(location.hash!=="#coverage/run")return;
  document.getElementById("report-tab-coverage")?.click();
  document.querySelector("#report-view-coverage .coverage-section")?.dispatchEvent(new CustomEvent("coverage-scope",{detail:assembly}));
}

window.addEventListener("hashchange",followCoverageLink);
if(location.hash)followCoverageLink();

// a click outside a matrix clears its selected lane
document.addEventListener("click",event=>{
  const target=/** @type {Element} */(event.target);
  for(const panel of /** @type {Iterable<any>} */(document.querySelectorAll(".matrix-panel"))){
    const owner=panel.closest(".matrix-lanes-popover") || panel.closest(".scenario-sheet") || panel;
    const inMatrix=owner.contains(target) && target.closest(".matrix-cell,.matrix-resource,.matrix-connection,.matrix-summary,.matrix-lanes-tools,.resource-hover");
    if(!inMatrix)panel.clearMatrixSelection?.();
  }
},true);
