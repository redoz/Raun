// The resource matrix beside a step list: one lane per resource, links, and the lanes popover.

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

function matrixResourceKey(resource){
  return resource.resourceId || resource.id || JSON.stringify([resource.type,resource.key]);
}
const linkSource=reference=>matrixResourceKey({resourceId:reference.sourceId,type:reference.sourceType,key:reference.sourceKey});
const linkTarget=reference=>matrixResourceKey({resourceId:reference.targetId,type:reference.targetType,key:reference.targetKey});
const linksLane=(column,reference)=>column.keys.has(linkSource(reference)) || column.keys.has(linkTarget(reference));

// Every resource of the scenario by key: the listed ones, then any that only an effect names.
function matrixResources(sc){
  const resources=new Map((sc.resources || []).map(resource=>[matrixResourceKey(resource),resource]));
  for(const step of sc.steps)for(const effect of step.effects || []){
    const key=matrixResourceKey(effect);
    if(!resources.has(key))resources.set(key,{...effect,id:effect.resourceId});
  }
  return resources;
}

function matrixColors(resources){
  // Allocate once over all identities, never over the currently active lifetimes or columns.
  // Continue with new hues after the dashboard palette rather than recycling a prior color.
  return new Map(Array.from(resources.keys(),(key,index)=>{
    const hue=(17+index*137.508)%360;
    const color=index<CAT_SLOTS ? catVar(index) : "light-dark(hsl("+hue+" 68% 42%),hsl("+hue+" 68% 65%))";
    return [key,color];
  }));
}

function buildResourceMatrix(sc,drill,fullSize=false){
  const panel=el("div","matrix-panel"),scroll=el("div","matrix-scroll"),matrix=el("div","resource-matrix");
  scroll.tabIndex=0;scroll.setAttribute("role","region");scroll.setAttribute("aria-label","Resource activity by step for "+sc.displayName);
  const resources=matrixResources(sc),resourceColors=matrixColors(resources);
  const header=el("div","matrix-header"),title=coverageText("div","matrix-steps","Steps");
  header.appendChild(title);
  matrix.appendChild(header);matrix.appendChild(drill);scroll.appendChild(matrix);
  panel.appendChild(coverageText("p","matrix-scroll-hint","Scroll sideways to follow resource history."));panel.appendChild(scroll);
  drill.style.setProperty("--matrix-lane-width",(resources.size*112)+"px");
  drill.style.marginTop="0";
  // Rows join once the drill has steps: now, or when a collapsed card first opens (attachRows).
  let rows=[],selected=null,columns=[];
  function select(){
    const column=columns.find(column=>column.key===selected);
    for(const [index,row] of rows.entries()){
      const related=Boolean(column && (sc.steps[index].effects || []).some(effect=>column.keys.has(matrixResourceKey(effect))));
      row.classList.toggle("matrix-related",related);
      for(const cell of row.querySelectorAll(".matrix-cell,.matrix-continuation"))cell.classList.toggle("matrix-selected",cell.dataset.resourceColumn===selected);
    }
    for(const button of header.querySelectorAll(".matrix-resource"))button.setAttribute("aria-pressed",String(button.dataset.resourceColumn===selected));
    const relationships=column ? (sc.links || []).filter(reference=>linksLane(column,reference)) : [];
    for(const button of header.querySelectorAll(".matrix-resource")){
      const candidate=columns.find(candidate=>candidate.key===button.dataset.resourceColumn);
      const related=relationships.some(reference=>linksLane(candidate,reference));
      button.classList.toggle("matrix-reference",related && candidate.key!==selected);
    }
  }
  panel.clearMatrixSelection=()=>{selected=null;select();};
  // Capture Escape before existing snapshot handlers stop propagation inside the drill.
  const clearOnEscape=event=>{if(event.key==="Escape"){selected=null;select();closeResourceHover();}};
  panel.addEventListener("keydown",clearOnEscape,true);
  header.addEventListener("keydown",clearOnEscape,true);
  let connectionObserver=null,addSummaryCells=null,drawCurrent=null;
  (drill.openHooks ||= []).push(()=>drawCurrent?.());
  function renderColumns(){
    connectionObserver?.disconnect();
    panel.disposeMatrix=()=>connectionObserver?.disconnect();
    header.querySelectorAll(".matrix-resource").forEach(node=>node.remove());
    for(const row of rows)row.querySelectorAll(".matrix-cell,.matrix-continuation,.matrix-connection").forEach(node=>node.remove());
    drill.querySelector(':scope > .matrix-track-bridges')?.remove();
    const bridgeLayer=svgEl('svg',{class:'matrix-track-bridges','aria-hidden':'true'}),bridgeColumns=[];
    drill.appendChild(bridgeLayer);
    columns=Array.from(resources,([key,resource])=>({key,resource,keys:new Set([key]),members:[resource]}));
    const layout=panel.closest(".scenario-sheet") || matrix;
    layout.style.setProperty("--matrix-columns",(fullSize ? "" : "minmax(430px,1fr) ")+`repeat(${columns.length},112px)`);
    layout.style.setProperty("--matrix-min-width",((fullSize ? 0 : 430)+112*columns.length)+"px");
    columns.forEach((column,columnIndex)=>{
      const color=column.keys.size===1 ? resourceColors.get(column.keys.values().next().value) : "var(--border-strong)",button=laneHeading(sc,column,color);
      button.addEventListener("click",()=>{selected=selected===column.key ? null : column.key;select();});header.appendChild(button);
      const hits=sc.steps.map(step=>(step.effects || []).filter(effect=>column.keys.has(matrixResourceKey(effect))));
      const first=hits.findIndex(effects=>effects.length),last=hits.findLastIndex(effects=>effects.length);
      const trackCells=[];
      rows.forEach((row,index)=>{
        const track=column.keys.size===1 && first<last && index>=first && index<=last;
        const cell=el("div","matrix-cell"+(track ? " matrix-track" : ""));
        if(track)trackCells.push({row,cell});
        if(track && index===first)cell.classList.add("matrix-track-first");
        if(track && index===last)cell.classList.add("matrix-track-last");
        cell.dataset.resourceColumn=column.key;cell.style.gridColumn=String(columnIndex+(fullSize ? 1 : 2));cell.style.setProperty("--resource-color",color);
        for(const effect of hits[index]){
          const event=effectButton(effect,sc.steps[index],resourceColors);
          event.addEventListener("click",click=>{
            click.stopPropagation();selected=column.key;select();
            event.focus({preventScroll:true});
          });cell.appendChild(event);
        }
        const continuation=el("div","matrix-continuation"+(track && index<last ? " matrix-track" : ""));continuation.setAttribute("aria-hidden","true");
        continuation.dataset.resourceColumn=column.key;continuation.style.gridColumn=String(columnIndex+(fullSize ? 1 : 2));continuation.style.setProperty("--resource-color",color);
        row.appendChild(cell);row.appendChild(continuation);
      });
      if(trackCells.length>1){
        const path=svgEl('path');path.dataset.resourceColumn=column.key;path.style.setProperty('--resource-color',color);
        bridgeLayer.appendChild(path);bridgeColumns.push({path,cells:trackCells});
      }
    });
    const connections=connectLinkedEffects(sc,rows,resourceColors);
    const drawConnections=()=>drawMatrixLines(drill,rows,bridgeLayer,bridgeColumns,connections);
    connectionObserver=new ResizeObserver(drawConnections);
    drawCurrent=drawConnections;
    connectionObserver.observe(drill);
    for(const row of rows){connectionObserver.observe(row);for(const event of row.querySelectorAll(".matrix-event"))connectionObserver.observe(event);}
    // The observer draws on first layout; fonts can change metrics later.
    document.fonts.ready.then(drawConnections);
    select();
  }
  if(!fullSize){
    const summary=coverageText('button','matrix-summary matrix-summary-header','◈');
    summary.type='button';summary.setAttribute('aria-label','Show all resource lanes');
    summary.setAttribute('aria-haspopup','dialog');header.appendChild(summary);
    addSummaryCells=()=>rows.forEach((row,index)=>{
      const effects=sc.steps[index].effects || [];
      const cell=el('div','matrix-summary-cell');
      if(effects.length){
        const trigger=coverageText('button','matrix-summary','◈ '+new Set(effects.map(matrixResourceKey)).size);
        trigger.type='button';trigger.setAttribute('aria-label','Show resource lanes for '+sc.steps[index].displayName);
        trigger.setAttribute('aria-haspopup','dialog');cell.appendChild(trigger);
        trigger.addEventListener('click',()=>openLanes(trigger,index));
      }
      row.appendChild(cell);
    });
    summary.addEventListener('click',()=>openLanes(summary));
    let popup=null;
    function openLanes(trigger,index){
      if(popup?.matches(':popover-open')){popup.hidePopover();return;}
      popup?.disposeLanes();
      popup=openResourceLanes(sc,panel,rows,resources.size,trigger,index,closed=>{if(popup===closed)popup=null;});
    }
    panel.configureCompact=owner=>bindLaneToggle(owner,resources.size);
  }
  const attachRows=()=>{
    rows=Array.from(drill.querySelectorAll(".step-list .step-entry"));
    for(const row of rows)row.classList.add("matrix-row");
    for(const mention of drill.querySelectorAll('.message-resource')){
      const color=resourceColors.get(mention.dataset.messageResource);
      if(color)mention.style.setProperty('--resource-color',color);
    }
    addSummaryCells?.();
    renderColumns();
  };
  // Header columns belong to the heading row, which shows even while the card is collapsed.
  if(drill.querySelector(".step-entry"))attachRows();else{renderColumns();panel.attachRows=attachRows;}
  return panel;
}

// A lane's heading: the resource's name and type, with its links to others in the tooltip.
function laneHeading(sc,column,color){
  const button=el("button","matrix-resource");
  button.type="button";button.dataset.resourceColumn=column.key;button.style.setProperty("--resource-color",color);button.setAttribute("aria-pressed","false");
  button.appendChild(document.createTextNode(column.resource.label || column.resource.key));
  button.appendChild(coverageText("small","",column.resource.type));
  const relationships=(sc.links || []).filter(reference=>linksLane(column,reference));
  const relationshipText=relationships.map(reference=>reference.sourceType+" "+reference.sourceKey+" "+
    reference.role+" "+reference.targetType+" "+reference.targetKey).join("; ");
  button.title=column.members.map(resource=>resource.type+": "+resource.key).join("\n")+(relationshipText ? "\n"+relationshipText : "");
  const accessibleName=(column.resource.label || column.resource.key)+", "+column.resource.type;
  button.setAttribute("aria-label",accessibleName+". Highlight touching steps"+(relationshipText ? ". "+relationshipText : ""));
  return button;
}

function effectButton(effect,step,resourceColors){
  const event=el("button","matrix-event");event.type="button";event.textContent=effect.actionName ?? effect.effect;
  event.dataset.matrixResource=matrixResourceKey(effect);event.dataset.matrixEffect=effect.effect;
  event.style.setProperty("--resource-color",resourceColors.get(matrixResourceKey(effect)));
  if(effect.resourceId){event.dataset.messageResource=effect.resourceId;event.dataset.resourceActivity=effect.resourceId;}
  else{event.classList.add("res-chip");event.dataset.res=effect.type+":"+effect.key;}
  if(effect.data!=null)event.setAttribute("data-resource-data",effect.data);
  event.dataset.resourceEvent=effect.actionName ?? effect.effect;
  event.title=(effect.actionName ?? effect.effect)+" "+effect.type+": "+effect.key;
  event.setAttribute("aria-label",event.title+". Show evidence for "+step.displayName);
  return event;
}

// Anchor connectors to badge edges, not assumed text widths or the expanded row's midpoint.
function connectLinkedEffects(sc,rows,resourceColors){
  const connections=[];
  rows.forEach(row=>{
    const events=Array.from(row.querySelectorAll(".matrix-event"));
    for(const reference of sc.links || []){
      const subject=linkSource(reference);
      const target=linkTarget(reference);
      const source=events.find(event=>event.dataset.matrixResource===target && event.dataset.matrixEffect);
      const destination=events.find(event=>event.dataset.matrixResource===subject && ["Create","Read","Update","Delete"].includes(event.dataset.matrixEffect));
      if(!source || !destination || source.parentElement===destination.parentElement)continue;
      const svg=document.createElementNS("http://www.w3.org/2000/svg","svg");
      svg.classList.add("matrix-connection");svg.setAttribute("role","img");
      svg.setAttribute("aria-label",reference.targetType+" "+reference.targetKey+" "+reference.role+" → "+destination.dataset.matrixEffect+" "+reference.sourceType+" "+reference.sourceKey);
      svg.style.setProperty("--resource-color",resourceColors.get(target));
      const path=document.createElementNS(svg.namespaceURI,"path"),arrow=document.createElementNS(svg.namespaceURI,"path");
      arrow.classList.add("matrix-arrow");svg.append(path,arrow);row.appendChild(svg);
      connections.push({row,source,destination,svg,path,arrow});
    }
  });
  return connections;
}

// Draws the lane lines across gaps between rows, and the arrows between linked effects.
function drawMatrixLines(drill,rows,bridgeLayer,bridgeColumns,connections){
  // A collapsed card has nothing to draw; measuring it would still force a style and layout pass.
  // Its rows resize when it opens, and the observer draws then.
  if(drill.closest('.card.collapsed'))return;
  // Measure everything first, then write: interleaving reads and writes forces a layout per row.
  const sheet=drill.getBoundingClientRect();
  if(!sheet.width || !sheet.height)return;
  const writes=[()=>bridgeLayer.setAttribute('viewBox','0 0 '+Math.max(1,sheet.width)+' '+Math.max(1,sheet.height))];
  for(const {path,cells} of bridgeColumns){
    const visible=cells.map(({row,cell})=>({row:row.getBoundingClientRect(),cell:cell.getBoundingClientRect()})).filter(({row,cell})=>row.height>0 && cell.width>0);
    const segments=[];
    for(let index=1;index<visible.length;index++){
      const previous=visible[index-1],next=visible[index];
      if(next.row.top<=previous.row.bottom)continue;
      const x=(previous.cell.left+previous.cell.right)/2-sheet.left;
      segments.push('M '+x+' '+(previous.row.bottom-sheet.top)+' V '+(next.row.top-sheet.top));
    }
    writes.push(()=>path.setAttribute('d',segments.join(' ')));
  }
  for(const row of rows){
    const bundle=connections.filter(connection=>connection.row===row);
    if(!bundle.length)continue;
    const bounds=row.getBoundingClientRect(),cell=row.querySelector(".matrix-cell").getBoundingClientRect();
    if(!bounds.width || !bounds.height)continue;
    const center=(cell.top+cell.bottom)/2-bounds.top;
    const badges=bundle.map(connection=>({connection,from:connection.source.getBoundingClientRect(),to:connection.destination.getBoundingClientRect()}));
    const spacing=Math.min(5,Math.max(1,(Math.min(...badges.flatMap(({from,to})=>[from.height,to.height]))-6)/Math.max(1,bundle.length-1)));
    badges.forEach(({connection:{svg,path,arrow},from,to},index)=>{
      const direction=from.left<to.left ? 1 : -1;
      const sx=(direction>0 ? from.right : from.left)-bounds.left;
      const ex=(direction>0 ? to.left-2 : to.right+2)-bounds.left;
      const y=center+(index-(bundle.length-1)/2)*spacing;
      writes.push(()=>{
        svg.setAttribute("viewBox","0 0 "+bounds.width+" "+bounds.height);
        // A centered parallel bundle passes behind intervening opaque resource badges.
        path.setAttribute("d","M "+sx+" "+y+" H "+ex);
        arrow.setAttribute("d","M "+ex+" "+y+" l "+(-direction*4)+" -2 v 4 Z");
      });
    });
  }
  for(const write of writes)write();
}

// Opens all lanes in a popover beside the card, each row level with its step. Returns the popover.
function openResourceLanes(sc,panel,rows,laneCount,trigger,index,onDispose){
  const opened=el('section','matrix-lanes-popover');opened.setAttribute('popover','auto');
  opened.setAttribute('role','dialog');opened.setAttribute('aria-label','Resource lanes for '+sc.displayName);
  const tools=el('div','matrix-lanes-tools'),close=coverageText('button','','×');
  close.type='button';close.setAttribute('aria-label','Close resource lanes');
  const laneDrill=el('div','drill scenario-drill open'),list=el('div','step-list');laneDrill.appendChild(list);
  for(const step of sc.steps){
    const row=el('div','step-entry status-'+step.status);row.dataset.step=step.stepId;
    row.setAttribute('aria-label',step.displayName);list.appendChild(row);
  }
  bindResourceMessages(laneDrill,sc);
  const expanded=buildResourceMatrix(sc,laneDrill,true);
  addLaneArrows(tools,expanded);
  tools.appendChild(close);opened.append(expanded,tools);
  const card=panel.closest('.card'),sourceHeader=card.querySelector('.scenario-heading-row');
  const overlayRows=Array.from(list.children);
  card.appendChild(opened);opened.showPopover();trigger.setAttribute('aria-expanded','true');
  let restoreFocus=false,disposed=false,frame=null;
  const align=()=>{
    frame=null;if(disposed)return;
    if(card.classList.contains('collapsed')){opened.hidePopover();return;}
    const rect=card.getBoundingClientRect(),width=Math.min(880,innerWidth-24,laneCount*112);
    opened.style.top=rect.top+'px';opened.style.left=Math.max(12,Math.min(rect.right-width,innerWidth-width-12))+'px';
    opened.style.width=width+'px';opened.style.height=rect.height+'px';
    const visible=card.closest('.report-view')?.getBoundingClientRect() || {top:0,left:0,right:innerWidth,bottom:innerHeight};
    const left=parseFloat(opened.style.left);
    opened.style.clipPath=`inset(${Math.max(-tools.offsetHeight,visible.top-rect.top)}px ${Math.max(-4,left+width-visible.right)}px ${Math.max(-4,rect.bottom-visible.bottom)}px ${Math.max(-4,visible.left-left)}px)`;
    const headingRect=sourceHeader.getBoundingClientRect();
    expanded.querySelector('.matrix-header').style.height=headingRect.height+'px';
    laneDrill.style.paddingTop=Math.max(0,(rows[0]?.getBoundingClientRect().top ?? headingRect.bottom)-headingRect.bottom)+'px';
    let previousBottom=rows[0]?.getBoundingClientRect().top ?? headingRect.bottom;
    overlayRows.forEach((row,i)=>{
      const bounds=rows[i].getBoundingClientRect();
      row.hidden=bounds.height===0;
      if(row.hidden)return;
      row.style.marginTop=Math.max(0,bounds.top-previousBottom)+'px';
      row.style.height=bounds.height+'px';
      row.style.gridTemplateRows=getComputedStyle(rows[i]).gridTemplateRows;
      previousBottom=bounds.bottom;
    });
  };
  const schedule=()=>{if(frame===null)frame=requestAnimationFrame(align);};
  const observer=new ResizeObserver(align);observer.observe(card);for(const row of rows)observer.observe(row);
  document.addEventListener('scroll',schedule,true);window.addEventListener('resize',schedule);
  close.addEventListener('click',()=>{restoreFocus=true;opened.hidePopover();});
  opened.addEventListener('keydown',event=>{if(event.key==='Escape')restoreFocus=true;},true);
  opened.disposeLanes=()=>{
    if(disposed)return;disposed=true;
    closeResourceHover();expanded.disposeMatrix?.();observer.disconnect();if(frame!==null)cancelAnimationFrame(frame);
    document.removeEventListener('scroll',schedule,true);window.removeEventListener('resize',schedule);
    opened.remove();onDispose(opened);
    trigger.setAttribute('aria-expanded','false');if(restoreFocus)trigger.focus({preventScroll:true});
  };
  opened.addEventListener('toggle',event=>{if(event.newState==='closed')opened.disposeLanes();});
  if(index!==undefined)overlayRows[index].classList.add('focus');
  align();close.focus({preventScroll:true});
  return opened;
}

function addLaneArrows(tools,expanded){
  const scroller=expanded.querySelector('.matrix-scroll');
  let arrowTarget=null;
  scroller.addEventListener('scrollend',()=>{if(arrowTarget!==null && Math.abs(scroller.scrollLeft-arrowTarget)<1)arrowTarget=null;});
  for(const event of ['wheel','pointerdown','keydown'])scroller.addEventListener(event,()=>{arrowTarget=null;});
  for(const [name,glyph,direction] of /** @type {[string,string,number][]} */([['Scroll resource lanes left','‹',-1],['Scroll resource lanes right','›',1]])){
    const arrow=coverageText('button','',glyph);arrow.type='button';arrow.setAttribute('aria-label',name);
    arrow.addEventListener('click',()=>{
      const columnWidth=expanded.querySelector('.matrix-resource').getBoundingClientRect().width;
      arrowTarget=Math.max(0,Math.min(scroller.scrollWidth-scroller.clientWidth,(arrowTarget ?? scroller.scrollLeft)+direction*columnWidth));
      scroller.scrollTo({left:arrowTarget,behavior:matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth'});
    });tools.appendChild(arrow);
  }
}

// The card's button that shows its lanes or folds them into one activity column.
function bindLaneToggle(owner,laneCount){
  const sheet=owner.querySelector('.scenario-sheet');
  // Lanes that fit show inline unless the viewer collapsed them; lanes that do not fit collapse
  // to the activity column unless the viewer expanded this scenario's (then they scroll).
  let expanded=false;
  const toggle=cardTool(owner.closest('.card'),'matrix-toggle','',()=>{
    const collapse=!sheet.classList.contains('matrix-compact');
    expanded=!collapse;setViewPrefs({lanesCollapsed:collapse});
  });
  const card=owner.closest('.card');
  // Collapsed cards hide the lanes, so they wait to be measured until they open.
  const update=(force=false)=>{
    if(!force && card.classList.contains('collapsed'))return;
    const fits=owner.clientWidth>=430+112*laneCount+20;
    const compact=viewPrefs.lanesCollapsed || !fits && !expanded;
    toggle.setAttribute('aria-label',compact ? 'Expand resources' : 'Collapse resources');
    toggle.querySelector('svg').innerHTML='<path d="'+(compact ? 'M9 2l-4 4 4 4M15 2l-4 4 4 4' : 'M1 2l4 4-4 4M7 2l4 4-4 4')+'" stroke="currentColor" stroke-width="1.5" fill="none" stroke-linecap="round"/>';
    sheet.classList.toggle('matrix-compact',compact);
    sheet.style.setProperty('--matrix-columns',compact ? 'minmax(0,1fr) 48px' : `minmax(430px,1fr) repeat(${laneCount},112px)`);
    sheet.style.setProperty('--matrix-min-width',compact ? '0px' : (430+112*laneCount)+'px');
  };
  const observer=new ResizeObserver(()=>update());observer.observe(owner);update(true);onViewChange(owner,update);
  (card.openHooks ||= []).push(update);
}
