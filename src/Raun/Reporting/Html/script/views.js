// The run header and the tabs that switch between views.

function buildRunHeader(report){
  const row=el("div","run-summary-items"), sum=report.summary, tabs=el("nav");
  row.setAttribute("data-run-status",sum.failed > 0 || report.aborted || report.faults || report.notRun ? "fail" : "pass");
  tabs.id="report-tabs";tabs.setAttribute("aria-label","Report views");row.appendChild(tabs);
  const metric=(label,value,kind="",parent=row)=>{
    const item=el("span","summary-metric");
    if(kind)item.setAttribute("data-status",kind);
    item.appendChild(coverageText("span","summary-label",label));
    item.appendChild(coverageText("span","summary-number",String(value)));
    parent.appendChild(item);return item;
  };
  const section=(key,label)=>{
    const button=el("button","report-tab summary-section");button.type="button";button.dataset.view=key;button.setAttribute("aria-label",label);
    button.appendChild(coverageText("span","summary-section-title",label));tabs.appendChild(button);return button;
  };
  const tests=section("tests","Scenarios");
  tests.setAttribute("aria-description",sum.passed+" passed, "+sum.failed+" failed, "+sum.skipped+" skipped");
  metric("Passed",sum.passed,"pass",tests);metric("Failed",sum.failed,"fail",tests);metric("Skipped",sum.skipped,"skip",tests);
  if(report.coverage){
    const coverage=section("coverage","Coverage"), available=report.coverage.status==="available";
    const counts=available ? (report.coverage.categories || []).find(category=>category.category===4)?.counts || {} : {};
    const total=coverageMeasurable(counts), covered=counts.covered || 0, paths=available ? report.coverage.branchPaths : null;
    const score=el("span","summary-score");
    score.title=total ? covered+" of "+total+" logic branches covered: every outcome observed."
      : "No measurable logic branches. Coverage may be unavailable or still pending.";
    if(counts.unknown)score.title+=" "+counts.unknown+" can't tell from this coverage data and are not scored.";
    const logical=total ? Math.round(100*covered/total)+"%" : "—", overall=paths?.total ? Math.round(100*paths.covered/paths.total)+"%" : "—";
    score.appendChild(coverageText("span","summary-label","Logical"));score.appendChild(coverageText("span","summary-number",logical));

    coverage.appendChild(score);
    metric("Total",overall,"",coverage).title=paths?.total ? paths.covered+" of "+paths.total+" collector branch paths taken at least once."
      : "Collector branch-path coverage is unavailable or still pending.";
    coverage.setAttribute("aria-description","Logical "+logical+", total "+overall);
  }
  const times=el("div","summary-times");row.appendChild(times);
  if(report.coverage || report.statementCoverage)times.appendChild(runCoverageInfo(report.coverage));
  metric("Wall clock",fmtDur(sum.totalMs),"",times).classList.add("summary-time-box");
  const generated=el("button","summary-time-box generated-toggle");generated.type="button";generated.setAttribute("data-generated","true");
  const label=coverageText("span","summary-label","Generated · UTC"), timestamp=el("time","summary-number");
  timestamp.setAttribute("datetime",report.generatedAtUtc);generated.appendChild(label);generated.appendChild(timestamp);times.appendChild(generated);
  let local=false;
  const updateGenerated=()=>{
    const zone=local ? Intl.DateTimeFormat().resolvedOptions().timeZone : "UTC";
    const date=new Date(report.generatedAtUtc);
    const parts=Number.isNaN(date.getTime()) ? null : new Intl.DateTimeFormat("en-GB",{timeZone:zone,year:"numeric",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",second:"2-digit",hourCycle:"h23"}).formatToParts(date);
    const value=type=>parts.find(part=>part.type===type).value;
    timestamp.textContent=parts ? value("year")+"-"+value("month")+"-"+value("day")+" "+value("hour")+":"+value("minute")+":"+value("second") : "Unavailable";
    label.textContent="Generated · "+zone;generated.setAttribute("aria-pressed",String(local));
    generated.title=local ? "Show generated time in UTC" : "Show generated time in your local timezone";
  };
  generated.addEventListener("click",()=>{local=!local;updateGenerated();});updateGenerated();
  return row;
}

function buildReportViews(views,tabHost,onChange,initial){
  const host=el("div","report-views"), built=new Set(), buttons=[], panels=[];
  tabHost.setAttribute("role","tablist");
  const select=key=>{
    views.forEach((view,index)=>{
      const active=view.key===key, panel=panels[index], button=buttons[index];
      if(active && !built.has(key)){panel.appendChild(view.build());built.add(key);}
      panel.hidden=!active;button.setAttribute("aria-selected",String(active));button.setAttribute("tabindex",active ? "0" : "-1");
    });
    onChange(key);
  };
  views.forEach((view,index)=>{
    const panel=el("div","report-view"), existing=Array.from(tabHost.querySelectorAll("button")).find(button=>button.dataset.view===view.key), button=existing || coverageText("button","report-tab",view.label);
    panel.id="report-view-"+view.key;panel.setAttribute("role","tabpanel");panel.setAttribute("aria-labelledby","report-tab-"+view.key);
    button.type="button";button.id="report-tab-"+view.key;button.setAttribute("role","tab");button.setAttribute("aria-controls",panel.id);
    button.addEventListener("click",()=>select(view.key));
    button.addEventListener("keydown",event=>{
      let next=index;
      if(event.key==="ArrowRight")next=(index+1)%views.length;
      else if(event.key==="ArrowLeft")next=(index+views.length-1)%views.length;
      else if(event.key==="Home")next=0;
      else if(event.key==="End")next=views.length-1;
      else return;
      event.preventDefault();select(views[next].key);buttons[next].focus();
    });
    panels.push(panel);buttons.push(button);host.appendChild(panel);if(!existing)tabHost.appendChild(button);
  });
  select(initial || views[0].key);return host;
}
