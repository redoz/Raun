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

