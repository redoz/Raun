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
    function reportIdentifierHtml(value,fullName,className,sourceUrl){
      if(!value)return "";
      let address=null;
      try{const parsed=new URL(sourceUrl);if(['https:','http:'].includes(parsed.protocol))address=parsed.href;}catch{}
      const tag=address ? 'a' : 'span';
      return '<span class="report-meta"><'+tag+' class="leading-ellipsis '+className+'" title="'+esc(fullName)+'"'+
        (address ? ' href="'+esc(address)+'" target="_blank" rel="noopener noreferrer"' : '')+'><span dir="ltr">'+esc(value)+'</span></'+tag+'></span>';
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
    function renderAll(){
      if(reportApp)return;
      for(const tag of new URLSearchParams(location.search).getAll("tag"))selectedTags.add(tag);
      const views=[{key:"tests",label:"Scenarios",build:()=>buildTestsReport(model,sc=>renderScenario(sc))}];
      if(model.coverage || model.statementCoverage)views.push({key:"coverage",label:"Coverage",build:()=>{
        const index=model.statementCoverage && indexStatementCoverage(model.statementCoverage,model.scenarios);
        if(!model.coverage)return statementSourceReport(index);
        const report=buildCoverageReport(model.coverage,index);
        if(index && model.coverage.status!=="available")report.appendChild(statementSourceReport(index));
        return report;
      }});
      reportApp=buildReportViews(views,document.getElementById("report-tabs"),key=>{document.body.dataset.reportView=key;},"tests");
      report.replaceChildren(reportApp);
    }
    renderAll();
    function followScenarioLink(){
      const test=model.scenarios.find(sc=>location.hash==="#"+encodeURIComponent("scenario-"+sc.scenarioId));
      if(!test)return;
      document.querySelector(".statement-popover:popover-open")?.hidePopover();
      document.getElementById("report-tab-tests").click();
      if(!scenarioMatchesTags(test))setSelectedTags([]);
      const card=setExpanded(test,true);
      card?.querySelector(".card-head")?.focus({preventScroll:true});
      card?.scrollIntoView({block:"start"});
    }
    function followCoverageLink(){
      const prefix="#coverage/assembly/";
      let assembly=null;
      if(location.hash.startsWith(prefix)){
        try{assembly=decodeURIComponent(location.hash.slice(prefix.length));}catch{return;}
      }else if(location.hash!=="#coverage/run")return;
      document.getElementById("report-tab-coverage")?.click();
      document.querySelector("#report-view-coverage .coverage-section")?.dispatchEvent(new CustomEvent("coverage-scope",{detail:assembly}));
    }
    function followReportLink(){
      if(location.hash.startsWith("#coverage/"))followCoverageLink();else followScenarioLink();
    }
    window.addEventListener("hashchange",followReportLink);
    if(location.hash)followReportLink();
    // small helper: create a namespaced SVG element with a set of attributes
    function svgEl(tag, attrs){
      const e = document.createElementNS("http://www.w3.org/2000/svg", tag);
      if (attrs) for (const k in attrs) e.setAttribute(k, attrs[k]);
      return e;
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

    function transitionStep(entry,on,requestedKind){
      const body=entry.querySelector(':scope > .step-body');if(!body)return;
      const visible=getComputedStyle(body).display!=='none';
      const start=visible ? body.getBoundingClientRect().height : 0;
      const style=body && getComputedStyle(body),top=visible ? style.marginTop : '0px',bottom=visible ? style.marginBottom : '0px';
      entry.stepAnimation?.cancel();entry.stepAnimation=null;
      entry.classList.toggle('open',on);entry.classList.remove('step-animating');
      const kind=requestedKind || entry.dataset.evidenceKind || entry.querySelector('.step-evidence-toggle')?.dataset.evidence;
      entry.dataset.evidenceKind=kind;
      if(on)for(const panel of body.querySelectorAll('[data-evidence-panel]'))panel.hidden=panel.dataset.evidencePanel!==kind;
      for(const control of entry.querySelectorAll('.step-evidence-toggle'))control.setAttribute('aria-expanded',String(on && control.dataset.evidence===kind));
      body.inert=!on;
      if(window.matchMedia('(prefers-reduced-motion: reduce)').matches)return;
      const end=on ? body.getBoundingClientRect().height : 0,target=getComputedStyle(body);
      if(Math.abs(start-end)<1)return;
      const endTop=on ? target.marginTop : '0px',endBottom=on ? target.marginBottom : '0px';
      entry.classList.add('step-animating');
      const animation=body.animate([
        {height:start+'px',marginTop:top,marginBottom:bottom,opacity:start ? 1 : 0},
        {height:end+'px',marginTop:endTop,marginBottom:endBottom,opacity:on ? 1 : 0}
      ],{duration:160,easing:'cubic-bezier(.2,.8,.2,1)'});
      entry.stepAnimation=animation;
      animation.finished.then(()=>{if(entry.stepAnimation===animation){entry.classList.remove('step-animating');entry.stepAnimation=null;}},()=>{});
    }

    function installScenarioMatrix(card,head,body,drillHost,sc,drill){
      const reveal=el('div','scenario-reveal');reveal.inert=card.classList.contains('collapsed');
      body.replaceWith(reveal);reveal.appendChild(body);
      if(!(sc.resources || []).length && !sc.steps.some(step=>step.effects?.length))return;
      const panel=buildResourceMatrix(sc,drill);drillHost.replaceChildren(panel);
      const matrix=panel.querySelector('.resource-matrix'),header=matrix.querySelector('.matrix-header');
      const title=header.querySelector('.matrix-steps');
      title.className='scenario-heading';title.replaceChildren(head);header.className='scenario-heading-row';
      const contents=panel.querySelector('.matrix-scroll'),owner=el('div','matrix-scroll scenario-scroll'),sheet=el('div','scenario-sheet');
      owner.tabIndex=0;owner.setAttribute('role','region');owner.setAttribute('aria-label',contents.getAttribute('aria-label'));
      contents.className='matrix-contents';contents.removeAttribute('tabindex');contents.removeAttribute('role');contents.removeAttribute('aria-label');
      for(const property of ['--matrix-columns','--matrix-min-width']){
        sheet.style.setProperty(property,matrix.style.getPropertyValue(property));matrix.style.removeProperty(property);
      }
      sheet.appendChild(header);sheet.appendChild(reveal);owner.appendChild(sheet);card.appendChild(owner);card.classList.add('matrix-card');panel.configureCompact?.(owner);
    }

    document.addEventListener("click",event=>{
      for(const panel of document.querySelectorAll(".matrix-panel")){
        const owner=panel.closest(".matrix-lanes-popover") || panel.closest(".scenario-sheet") || panel;
        const inMatrix=owner.contains(event.target) && event.target.closest(".matrix-cell,.matrix-resource,.matrix-connection,.matrix-summary,.matrix-lanes-tools,.resource-hover");
        if(!inMatrix)panel.clearMatrixSelection?.();
      }
    },true);

