// The Scenarios view: cards, groups by class, the tag filter.

// Remember scenario expansion while the user switches views. Failed scenarios start open.
const expandedFor = new Map();
const isExpanded = (sc) => expandedFor.has(sc.scenarioId) ? expandedFor.get(sc.scenarioId) : sc.status === "failed";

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

function setExpanded(sc, on){
  expandedFor.set(sc.scenarioId, on);
  const card = report.querySelector('.card[data-scenario="' + CSS.escape(sc.scenarioId) + '"]');
  if (card) transitionScenario(card,on);
  return card;
}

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
// Tag filter: the picked tags (key:value) narrow the Scenarios view to the scenarios carrying any
// of them. The pick lives in the URL (?tag=area:auth&tag=...), so a filtered view can be reloaded
// or shared. A tag every scenario carries is filterable but left off the cards, where it is noise.
const tagText=(tag)=>tag.key+":"+tag.value;
const tagLabel=(tag)=>{const at=tag.indexOf(":");return at<0 ? tag : tag.slice(0,at)+": "+tag.slice(at+1);};
// Filled from the URL by renderAll, and shared by every card the Scenarios view renders.
const selectedTags=new Set();
let sharedTags=new Set();
const scenarioMatchesTags=(sc)=>!selectedTags.size || (sc.tags || []).some(tag=>selectedTags.has(tagText(tag)));

function setSelectedTags(next){
  const tags=[...next];
  selectedTags.clear();for(const tag of tags)selectedTags.add(tag);
  // A file:// page may refuse a URL rewrite; the filter still applies, it just is not remembered.
  try{const url=new URL(location.href);url.searchParams.delete("tag");for(const tag of selectedTags)url.searchParams.append("tag",tag);history.replaceState(history.state,"",url);}catch{}
  document.dispatchEvent(new Event("raun-tags"));
}
const toggleTag=(tag)=>{const next=new Set(selectedTags);if(next.has(tag))next.delete(tag);else next.add(tag);setSelectedTags(next);};

function onTagChange(node,update){
  const listener=()=>{if(node.isConnected)update();else document.removeEventListener("raun-tags",listener);};
  document.addEventListener("raun-tags",listener);
}

function sharedTagsOf(scenarios){
  if(scenarios.length<2)return new Set();
  return new Set((scenarios[0].tags || []).map(tagText).filter(tag=>scenarios.every(sc=>(sc.tags || []).some(t=>tagText(t)===tag))));
}

function buildTagFilter(scenarios){
  const known=[...new Set(scenarios.flatMap(sc=>(sc.tags || []).map(tagText)))];
  if(!known.length && !selectedTags.size)return null;
  const bar=el("div","tag-filter");bar.setAttribute("role","group");bar.setAttribute("aria-label","Filter scenarios by tag");
  const label=el("span","tag-filter-label");label.textContent="Tags";
  const options=el("span","tag-filter-options");
  const clear=el("button","tag-filter-clear");clear.type="button";clear.textContent="Clear";
  clear.addEventListener("click",()=>setSelectedTags([]));
  const count=el("span","tag-filter-count");count.setAttribute("aria-live","polite");
  const render=()=>{
    // A picked tag no scenario carries (from another run's URL) stays listed until it is unpicked.
    const tags=[...new Set([...known,...selectedTags])].sort((a,b)=>a.localeCompare(b));
    options.replaceChildren(...tags.map(tag=>{
      const option=el("button","tag-filter-option");option.type="button";option.dataset.tag=tag;option.textContent=tagLabel(tag);
      option.setAttribute("aria-pressed",String(selectedTags.has(tag)));
      option.addEventListener("click",()=>toggleTag(tag));
      return option;
    }));
    clear.hidden=!selectedTags.size;
    const shown=scenarios.filter(scenarioMatchesTags).length;
    count.textContent=selectedTags.size ? "Showing "+shown+" of "+scenarios.length+" scenario"+(scenarios.length===1 ? "" : "s") : "";
  };
  render();onTagChange(bar,render);
  bar.append(label,options,clear,count);
  return bar;
}

function buildTestsReport(run,render){
  const narrative=el("div","tests-narrative");
  const scenarios=run.scenarios || [];
  if(!scenarios.length)narrative.appendChild(coverageText("p","coverage-empty","No scenarios in this run."));
  sharedTags=sharedTagsOf(scenarios);
  const tagFilter=buildTagFilter(scenarios), shown=[];
  if(tagFilter)narrative.appendChild(tagFilter);
  for(const group of groupByClass(scenarios)){
    const section=el("section","group");
    const heading=el("h2","tests-class-name");heading.tabIndex=0;
    heading.innerHTML='<span class="tests-class-label">'+esc(group.label)+'</span>'+reportIdentifierHtml(group.type,group.type,"group-type",group.scenarios.find(sc=>sc.typeSourceUrl)?.typeSourceUrl);
    section.appendChild(heading);
    const body=el("div","group-body");
    const cards=group.scenarios.map(sc=>({sc,card:body.appendChild(render(sc))}));
    shown.push({section,cards});
    section.appendChild(body);
    narrative.appendChild(section);
  }
  if(tagFilter){
    // Hide rather than rebuild, so open cards and built step lists survive a change of filter.
    const apply=()=>{for(const {section,cards} of shown){
      let any=false;
      for(const {sc,card} of cards){const match=scenarioMatchesTags(sc);card.classList.toggle("tag-filtered",!match);any||=match;}
      section.classList.toggle("tag-filtered",!any);
    }};
    apply();onTagChange(narrative,apply);
  }
  return narrative;
}

function transitionScenario(card,on){
  const reveal=card.querySelector('.scenario-reveal'),style=getComputedStyle(card);
  const start=reveal?.getBoundingClientRect().height || 0;
  const top=style.marginTop,bottom=style.marginBottom;
  const opacity=start ? getComputedStyle(reveal).opacity : '0';
  card.scenarioAnimation?.cancel();card.scenarioAnimation=null;
  card.classList.toggle('collapsed',!on);card.classList.remove('is-animating');
  // Work skipped while collapsed (layout-dependent choices) catches up before the reveal is measured.
  // The reveal keeps a collapsed body laid out, so opening resizes nothing and no observer fires.
  if(on)for(const node of [card,...card.querySelectorAll('.drill')])for(const open of node.openHooks || [])open();
  if(!reveal)return;
  reveal.inert=!on;
  const end=on ? reveal.scrollHeight : 0,margin=on ? '8px' : '0px';
  if(window.matchMedia('(prefers-reduced-motion: reduce)').matches ||
    Math.abs(start-end)<1 && top===margin && bottom===margin)return;
  card.classList.add('is-animating');
  const animation=card.animate([
    {marginTop:top,marginBottom:bottom,'--scenario-reveal-height':start+'px','--scenario-reveal-opacity':opacity},
    {marginTop:margin,marginBottom:margin,'--scenario-reveal-height':end+'px','--scenario-reveal-opacity':on ? '1' : '0'}
  ],{duration:160,easing:'cubic-bezier(.2,.8,.2,1)'});
  card.scenarioAnimation=animation;
  animation.finished.then(()=>{if(card.scenarioAnimation===animation){card.classList.remove('is-animating');card.scenarioAnimation=null;}},()=>{});
}

function renderScenario(sc,workspace=false){
  return buildScenarioCard(sc,workspace);
}

function buildScenarioCard(sc,workspace=false){
  const card = el("section", "card s-" + sc.status + (isExpanded(sc) ? "" : " collapsed"));
  card.dataset.scenario = sc.scenarioId;
  if(!workspace)card.id="scenario-"+sc.scenarioId;

  // One compact narrative heading, with status carried by a quiet square mark.
  const head=el("div","card-head");
  if(!workspace)head.tabIndex=0;
  head.setAttribute("role",workspace ? "heading" : "button");
  if(workspace)head.setAttribute("aria-level","2");
  head.innerHTML='<span class="tw" aria-hidden="true"><svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M3 4.5 6 7.5 9 4.5"/></svg></span><span class="scenario-status '+esc(sc.status)+'" role="img" aria-label="'+esc(sc.status)+'"></span>'+
    '<span class="name"><span class="scenario-title">'+esc(sc.displayName)+'</span>'+reportIdentifierHtml(shortName(sc.methodName),sc.methodName,"scenario-method",sc.sourceUrl)+'</span><span class="dur">'+fmtDur(sc.durationMs)+'</span>';
  if(sc.waitedMs>0)head.innerHTML+='<div class="where">Queued'+(sc.waitedFor ? ' for '+esc(sc.waitedFor) : '')+' · '+fmtDur(sc.waitedMs)+'</div>';
  const ownTags=(sc.tags || []).map(tagText).filter(tag=>!sharedTags.has(tag));
  if(!workspace && ownTags.length){
    // Each chip toggles the tag filter; like a card tool it never expands or collapses the card.
    const tags=el("span","scenario-tags");
    for(const tag of ownTags){
      const chip=el("button","scenario-tag");chip.type="button";chip.dataset.tag=tag;chip.textContent=tagLabel(tag);
      chip.title="Show only scenarios tagged "+tag;chip.setAttribute("aria-pressed",String(selectedTags.has(tag)));
      chip.addEventListener("click",event=>{event.stopPropagation();toggleTag(tag);});
      chip.addEventListener("keydown",event=>{if(event.key==="Enter" || event.key===" ")event.stopPropagation();});
      tags.appendChild(chip);
    }
    head.appendChild(tags);
    onTagChange(tags,()=>{for(const chip of tags.children)chip.setAttribute("aria-pressed",String(selectedTags.has(chip.dataset.tag)));});
  }
  const toggle = () => { head.setAttribute("aria-expanded", String(!isExpanded(sc))); setExpanded(sc, !isExpanded(sc)); };
  if(!workspace){
  head.setAttribute("aria-expanded", String(isExpanded(sc)));
  head.addEventListener("click", event=>{if(!event.target.closest("a"))toggle();});
  head.addEventListener("keydown", (ev) => {
    if (ev.target.closest("a") || (ev.key !== "Enter" && ev.key !== " ")) return;
    toggle(); ev.preventDefault();
  });
  }
  card.appendChild(head);

  // body: scenario steps, indented beneath the heading
  const body = el("div", "card-body");
  card.appendChild(body);

  // one scenario-level drill panel: every step in run order. A collapsed card fills it on first
  // open, so a large report builds and lays out only headings.
  const drill = el("div", "drill scenario-drill open");
  let built = false;
  const build = () => {
    if (built) return;
    built = true;
    fillScenarioDrill(drill, sc);
    bindScenarioFlow(drill, sc);
    drill.closest(".matrix-panel")?.attachRows?.();
  };

  const drillHost = el("div", "drill-host");
  drillHost.appendChild(drill);
  body.appendChild(drillHost);

  // Build before the matrix installs (it adopts the rows), or defer to the first open, ahead of
  // the matrix's own open hook.
  if (workspace || isExpanded(sc)) build();
  else (card.openHooks ||= []).push(build);

  if(scenarioShowsTiming(sc)){
    const timing=cardTool(card,"timing-toggle",'<rect x="1" y="1" width="7" height="2.5" rx="1" fill="currentColor"/><rect x="4" y="4.75" width="8" height="2.5" rx="1" fill="currentColor"/><rect x="8" y="8.5" width="7" height="2.5" rx="1" fill="currentColor"/>',
      ()=>setViewPrefs({timing:!viewPrefs.timing}));
    timing.setAttribute("aria-label","Timing");
    const update=()=>timing.setAttribute("aria-pressed",String(viewPrefs.timing));
    update();onViewChange(timing,update);
  }
  if(!workspace)installScenarioMatrix(card,head,body,drillHost,sc,drill);
  return card;
}
