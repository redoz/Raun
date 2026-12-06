// The Coverage view: totals, the branch flow, the tree of assemblies, types and methods.

function coverageMeasurable(counts){
  const c=counts || {};
  return (c.covered || 0)+(c.partial || 0)+(c.uncovered || 0);
}

function coverageCounts(item, key){
  const category = (item.categories || []).find(value => value.category === key);
  return category ? category.counts : {};
}

function coverageSegments(counts){
  const c=counts || {};
  return COVERAGE_OUTCOMES.map(outcome=>({key:outcome.key,count:c[outcome.key] || 0,label:outcome.label.toLowerCase()}))
    .filter(segment=>segment.count);
}

function coverageBar(segments){
  const bar=el("div","coverage-bar"), total=segments.reduce((sum,segment)=>sum+segment.count,0);
  const description=segments.map(segment=>segment.count+" "+segment.label).join(" · ");
  bar.setAttribute("role","img"); bar.setAttribute("aria-label",description); bar.title=description;
  for (const segment of segments){
    const part=el("span","coverage-"+segment.key);
    part.style.width=(segment.count/total*100)+"%"; bar.appendChild(part);
  }
  return bar;
}

function coverageLabels(counts){
  const c=counts || {}, labels=[], measurable=coverageMeasurable(c);
  if (measurable) labels.push({key:"covered",text:(c.covered || 0)+" of "+measurable+" covered",
    explanation:"Every outcome the branch has was observed. Branches the coverage data cannot judge are not counted."});
  if (c.partial) labels.push({key:"partial",text:c.partial+" partly covered",
    explanation:"The branch ran, and at least one of its outcomes was shown not to run. Each one's source line says which, where the evidence shows it."});
  if (c.uncovered) labels.push({key:"uncovered",text:c.uncovered+" not covered",
    explanation:"The branch never ran."});
  if (c.unknown) labels.push({key:"unknown",text:c.unknown+" can't tell",
    explanation:"The coverage data cannot establish which outcomes ran. These branches are neither counted as covered nor missed; each one's source line explains why."});
  return labels;
}

function coverageAggregate(items){
  const categories=new Map();
  for (const item of items) for (const category of item.categories || []){
    if (!categories.has(category.category)) categories.set(category.category,{category:category.category,counts:{}});
    const counts=categories.get(category.category).counts;
    for (const [field,value] of Object.entries(category.counts)) if (typeof value === "number") counts[field]=(counts[field] || 0)+value;
  }
  return [...categories.values()];
}

function coverageHierarchy(types){
  const assemblies=new Map();
  for (const type of types){
    if (!assemblies.has(type.assembly)) assemblies.set(type.assembly,new Map());
    const namespaces=assemblies.get(type.assembly), ns=type.namespace ?? null;
    if (!namespaces.has(ns)) namespaces.set(ns,[]);
    const name=ns && type.name.startsWith(ns+".") ? type.name.slice(ns.length+1) : type.name;
    namespaces.get(ns).push({level:"type",name,categories:type.categories,children:(type.methods || []).map(method=>({
      level:"method",assembly:type.assembly,name:method.signature.startsWith(type.name+".") ? method.signature.slice(type.name.length+1) : method.signature,
      signature:method.signature,categories:method.categories,sources:method.sources || [],children:[]
    }))});
  }
  const children=[...assemblies].map(([name,namespaces])=>{
    const children=[...namespaces].map(([ns,children])=>({level:"namespace",name:ns ?? "(namespace unavailable)",
      categories:coverageAggregate(children),children}));
    for (const child of children) if (child.name === "") child.name="(global namespace)";
    return {level:"assembly",name,categories:coverageAggregate(children),children};
  });
  return {level:"run",name:"Whole run",categories:coverageAggregate(types),children};
}

function coverageMethodName(method){
  return method.signature==="<top-level-statements-entry-point>" ? "Top-level code" : method.signature.replace(/\(.+\)$/, "(…)");
}

function coverageNodeName(node){
  return node.level==="method" ? coverageMethodName({signature:node.name}) : node.name;
}

function coverageKinds(categories){
  const order=key=>key==null ? COVERAGE_KINDS.length : key;
  return (categories || []).filter(category=>category.counts?.inventory).sort((a,b)=>order(a.category)-order(b.category));
}

function coverageLogicBar(counts){
  // The row bar pictures its score, covered of measurable; can't-tell branches show in the scope pane.
  return coverageBar(coverageSegments(counts).filter(segment=>segment.key!=="unknown"));
}

function coverageSplitter(parent, sizes={}, label){
  const splitter=el("div","coverage-splitter"), initial=sizes.list || 45, minimum=20, maximum=75;
  let value=initial, dragging=false;
  splitter.setAttribute("role","separator");splitter.setAttribute("tabindex","0");
  splitter.setAttribute("aria-orientation","vertical");splitter.setAttribute("aria-label",label);
  splitter.setAttribute("aria-valuemin",minimum);splitter.setAttribute("aria-valuemax",maximum);
  splitter.setAttribute("aria-valuenow",value);parent.style.setProperty("--coverage-list-size",value+"%");
  const update=next=>{value=Math.max(minimum,Math.min(maximum,next));parent.style.setProperty("--coverage-list-size",value+"%");sizes.list=value;splitter.setAttribute("aria-valuenow",Math.round(value));};
  const move=event=>{const bounds=parent.getBoundingClientRect();update(100*(event.clientX-bounds.left)/bounds.width);};
  splitter.addEventListener("pointerdown",event=>{if(event.button!==0)return;event.preventDefault();dragging=true;splitter.setPointerCapture(event.pointerId);});
  splitter.addEventListener("pointermove",event=>{if(dragging)move(event);});
  splitter.addEventListener("pointerup",()=>{dragging=false;});splitter.addEventListener("pointercancel",()=>{dragging=false;});
  splitter.addEventListener("keydown",event=>{
    if(event.key==="ArrowRight" || event.key==="ArrowLeft" || event.key==="Home"){
      event.preventDefault();update(event.key==="Home" ? initial : value+(event.key==="ArrowRight" ? 2 : -2));
    }
  });
  return splitter;
}

function coverageColumns(){
  return [
    {key:"name",label:"Scope",direction:1,value:node=>coverageNodeName(node).toLowerCase()},
    {key:"logic",label:"Logic covered",direction:1,value:node=>{const c=coverageCounts(node,4), measurable=coverageMeasurable(c);return measurable ? (c.covered || 0)/measurable : Infinity;}},
    {key:"missed",label:"Not covered",direction:-1,value:node=>coverageCounts(node,4).uncovered || 0},
    {key:"partial",label:"Partly covered",direction:-1,value:node=>coverageCounts(node,4).partial || 0}
  ];
}

function coverageSorted(nodes,sort){
  const columns=coverageColumns(), column=columns.find(column=>column.key===sort.key), name=columns[0].value;
  const compare=(a,b)=>a<b ? -1 : a>b ? 1 : 0;
  return [...nodes].sort((a,b)=>sort.direction*compare(column.value(a),column.value(b)) || compare(name(a),name(b)));
}

function coverageFlow(categories){
  const nodes=[], links=[];
  for (const category of categories || []){
    const c=category.counts || {}, key=category.category;
    if (!c.inventory) continue;
    const id="kind:"+key;
    nodes.push({id,label:coverageKindLabel(key),count:c.inventory,column:0,key});
    for (const outcome of COVERAGE_OUTCOMES){
      const count=c[outcome.key] || 0;
      if (count) links.push({from:id,to:"outcome:"+outcome.key,count,key:outcome.key});
    }
  }
  for (const outcome of COVERAGE_OUTCOMES){
    const id="outcome:"+outcome.key, count=links.filter(link=>link.to===id).reduce((sum,link)=>sum+link.count,0);
    if (count) nodes.push({id,label:outcome.label,count,column:1,key:outcome.key});
  }
  return {nodes,links};
}

function buildCoverageFlow(categories, onSelect, selection){
  const figure=el("figure","coverage-flow"), flow=coverageFlow(categories), total=flow.nodes.filter(node=>node.column===0).reduce((sum,node)=>sum+node.count,0);
  if (!total){figure.appendChild(coverageText("p","coverage-legend","No source branches found."));return figure;}
  const draw=span=>{
    const svg=svgEl("svg",{viewBox:"0 0 "+span+" 230",width:span,height:230,role:onSelect ? "group" : "img","aria-label":"Source coverage. "+flow.nodes.map(node=>node.label+": "+node.count).join(". ")});
    const defs=svgEl("defs"), pattern=svgEl("pattern",{id:"coverage-unknown-pattern",patternUnits:"userSpaceOnUse",width:6,height:6});
    pattern.appendChild(svgEl("rect",{width:6,height:6,fill:"#777d87"}));
    pattern.appendChild(svgEl("path",{d:"M-1 1L1 -1M0 6L6 0M5 7L7 5",stroke:"#adb2bb","stroke-width":1}));
    defs.appendChild(pattern);svg.appendChild(defs);
    const positions=new Map(), columns=[0,1].map(column=>flow.nodes.filter(node=>node.column===column));
    const height=190, gap=12, scale=(height-(Math.max(...columns.map(column=>column.length))-1)*gap)/total;
    const width=12, xs=[0,span-width];
    columns.forEach((column,index)=>{
      let y=30+(height-column.reduce((sum,node)=>sum+node.count*scale,0)-(column.length-1)*gap)/2;
      for (const node of column){positions.set(node.id,{x:xs[index],y,height:node.count*scale,incoming:0,outgoing:0});y+=node.count*scale+gap;}
    });
    for (const link of flow.links){
      const from=positions.get(link.from), to=positions.get(link.to), h=link.count*scale;
      const x1=from.x+width, x2=to.x, middle=(x1+x2)/2, y1=from.y+from.outgoing, y2=to.y+to.incoming;
      const path=svgEl("path",{d:`M${x1},${y1} C${middle},${y1} ${middle},${y2} ${x2},${y2} L${x2},${y2+h} C${middle},${y2+h} ${middle},${y1+h} ${x1},${y1+h} Z`,
        class:"coverage-flow-link coverage-flow-status-"+link.key});
      const title=svgEl("title");
      title.textContent=flow.nodes.find(node=>node.id===link.from).label+" → "+flow.nodes.find(node=>node.id===link.to).label+": "+link.count.toLocaleString()+" branches";
      if (onSelect){
        const selected=selection?.from===link.from && selection?.key===link.key;
        path.setAttribute("role","button");path.setAttribute("tabindex","0");path.setAttribute("aria-label",title.textContent);
        path.setAttribute("aria-pressed",String(selected));path.style.cursor="pointer";
        if (selection) path.style.opacity=selected ? ".75" : ".12";
        const activate=()=>onSelect({from:link.from,key:link.key,label:flow.nodes.find(node=>node.id===link.from).label+" → "+flow.nodes.find(node=>node.id===link.to).label});
        path.addEventListener("click",activate);
        path.addEventListener("keydown",event=>{if (event.key==="Enter" || event.key===" "){event.preventDefault();activate();}});
      }
      path.appendChild(title);svg.appendChild(path);from.outgoing+=h;to.incoming+=h;
    }
    for (const node of flow.nodes){
      const position=positions.get(node.id), group=svgEl("g"), cls="coverage-flow-"+(node.column===0 ? "kind-" : "status-")+node.key;
      group.appendChild(svgEl("rect",{x:position.x,y:position.y,width,height:position.height,class:cls}));
      const text=svgEl("text",{x:node.column===0?position.x+width+8:position.x-8,y:position.y+position.height/2+4,"text-anchor":node.column===0?"start":"end"});
      text.textContent=node.label+" · "+node.count.toLocaleString();
      group.appendChild(text);svg.appendChild(group);
    }
    ["Branch kind","Coverage outcome"].forEach((label,index)=>{
      const text=svgEl("text",{x:index===0?0:span,y:14,"text-anchor":index===0?"start":"end",class:"coverage-flow-heading"});text.textContent=label;svg.appendChild(text);
    });
    return svg;
  };
  // Fill the pane's width at 1:1 scale so labels keep the body text size.
  let span=620;figure.appendChild(draw(span));
  if (typeof ResizeObserver==="function"){
    const observer=new ResizeObserver(([entry])=>{
      if (!figure.isConnected){observer.disconnect();return;}
      const next=Math.max(340,Math.floor(entry.contentRect.width));
      if (next!==span){span=next;figure.replaceChildren(draw(span));}
    });
    observer.observe(figure);
  }
  return figure;
}

function coverageInBand(node,band){
  return !band || coverageFlow(node.categories).links.some(link=>link.from===band.from && link.key===band.key);
}

function buildCoverageScope(node,onSelectBand,band,overview){
  overview.replaceChildren(coverageText("h3","coverage-preview-name",node.level==="method" ? coverageMethodName(node) : node.name),buildCoverageFlow(node.categories,onSelectBand,band));
}

function buildScopeReview(node,band,statementIndex){
  const files=new Map();
  function collect(scope){
    if(scope.level!=="method"){for(const child of scope.children || [])collect(child);return;}
    for(const source of scope.sources || []){
      if(!matchesCoverageBand(source,band))continue;
      const key=scope.assembly+"\n"+source.path;
      if(!files.has(key))files.set(key,{assembly:scope.assembly,path:source.path,sources:[]});
      files.get(key).sources.push(source);
    }
  }
  collect(node);
  if(!files.size)return coverageText("p","coverage-caption",band?"No source snippets match this filter.":"No source snippets in this scope.");
  const review=el("div","coverage-review");
  for(const file of [...files.values()].sort((a,b)=>a.assembly.localeCompare(b.assembly)||a.path.localeCompare(b.path))){
    const section=el("details","coverage-review-file");section.open=true;
    const header=coverageText("summary","",file.assembly+" · "+file.path.split(/[\\/]/).slice(-2).join("/"));
    header.title=file.path;section.appendChild(header);
    section.appendChild(buildCoverageSource(fileReviewHunks(file.sources),band,source=>statementLines(statementIndex,file.assembly,source),false,
      source=>source.startLine===source.endLine?"Line "+source.startLine:"Lines "+source.startLine+"–"+source.endLine));
    review.appendChild(section);
  }
  return review;
}

function coverageRowTitle(node){
  const lines=node.level==="method" ? [node.signature] : [];
  for(const category of coverageKinds(node.categories))
    lines.push(coverageKindLabel(category.category)+": "+coverageLabels(category.counts).map(label=>label.text).join("; "));
  return lines.join("\n");
}

function runCoverageInfo(coverage){
  const assemblies=new Set((coverage?.types || []).map(type=>type.assembly));
  const available=coverage?.status==="available";
  const expandable=available || coverage?.diagnostics?.length>0;
  const summary=el(expandable?"button":"div","summary-time-box coverage-run-info");
  summary.appendChild(coverageText("span","summary-label",available?"Assemblies covered":"Run coverage"));
  summary.appendChild(coverageText("span","summary-number",available?String(assemblies.size):!coverage?"Statement coverage":coverage.status==="pending"?"Pending":"Unavailable"));
  if(!expandable)return summary;
  const details=el("div","coverage-collection"), notes=el("div","coverage-notes");
  notes.id="coverage-assembly-list";notes.setAttribute("popover","auto");
  summary.type="button";summary.setAttribute("popovertarget",notes.id);
  notes.ontoggle=event=>{
    if(event.newState!=="open")return;
    const rect=summary.getBoundingClientRect();
    notes.style.left=Math.max(8,Math.min(rect.left,innerWidth-notes.offsetWidth-8))+"px";
    notes.style.top=(rect.bottom+notes.offsetHeight+4<=innerHeight?rect.bottom+4:Math.max(8,rect.top-notes.offsetHeight-4))+"px";
  };
  details.appendChild(summary);
  const roots=new Set(), excluded=new Set(), warnings=[];
  const projects=new Map((coverage.projects || []).map(project=>[project.assembly,project]));
  for(const project of projects.values()){
    if(project.isRoot)roots.add(project.assembly);
    if(project.isExcluded)excluded.add(project.assembly);
  }
  const rootPrefix="Source scope: runtime dependencies of ", excludedSuffix=": excluded by coverage settings";
  for(const note of coverage.diagnostics || []){
    if(note.startsWith(rootPrefix)){if(!projects.size)roots.add(note.slice(rootPrefix.length));}
    else if(note.endsWith(excludedSuffix)){if(!projects.size)excluded.add(note.slice(0,-excludedSuffix.length));}
    else warnings.push(note);
  }
  function group(label,values,empty){
    const section=el("section",label==="Excluded"?"coverage-excluded":""),list=el("ul");
    section.appendChild(coverageText("h4","",label));
    for(const value of values){
      const row=el("li");
      const variant=!projects.size && label!=="Warnings" && /^(.*?)\s*\((net[\w.-]+)\)$/i.exec(value);
      const name=variant?variant[1]:value;
      const framework=label!=="Warnings" && (projects.get(name)?.targetFramework || variant?.[2]);
      const link=label==="Roots" || label==="Included";
      const item=coverageText(link?"a":"span",label==="Warnings"?"coverage-warning":"",name);
      if(link){
        item.href=assemblies.has(name)?"#coverage/assembly/"+encodeURIComponent(name):"#coverage/run";
        if(!assemblies.has(name))item.title="View coverage for this root’s dependency scope";
        item.onclick=event=>{
          if(event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)return;
          notes.hidePopover();
          if(location.hash===item.hash)followCoverageLink();
        };
      }
      row.appendChild(item);
      if(framework)row.appendChild(coverageText("span","coverage-framework",framework));
      list.appendChild(row);
    }
    section.appendChild(list.children.length?list:coverageText("span","coverage-caption",empty));
    notes.appendChild(section);
  }
  if(available){
    group("Roots",[...roots].sort(),"Not reported");
    group("Included",[...assemblies].sort(),"None");
    group("Excluded",[...excluded].sort(),"None reported");
  }
  if(warnings.length)group("Warnings",warnings);
  details.appendChild(notes);return details;
}

function buildCoverageReport(coverage, statementIndex){
  if(!coverage)return null;
  const section=el("section","coverage-section");section.setAttribute("aria-label","Branch coverage");
  const types=coverage.types || [];
  const body=el("div","coverage-body");section.appendChild(body);
  if(coverage.status!=="available"){
    body.appendChild(coverageText("p","coverage-caption",coverage.status==="pending"?"Waiting for coverage data":"Branch coverage unavailable"));
    for(const reason of coverage.diagnostics || [])body.appendChild(coverageText("p","coverage-warning",reason));
    return section;
  }
  const root=coverageHierarchy(types);root.categories=coverage.categories || [];
  const parents=new Map(), expanded=new Set([root]), sizes={}, sort={key:"name",direction:1};
  let selected=root, focusPending=false, band=null;
  const explorer=el("div","coverage-explorer"), treePane=el("section","coverage-tree-pane"), pane=el("section","coverage-preview");
  const workspace=el("div","coverage-findings");
  workspace.appendChild(treePane);workspace.appendChild(coverageSplitter(workspace,sizes,"Tree width"));workspace.appendChild(pane);
  explorer.appendChild(workspace);body.appendChild(explorer);
  const tree=el("div","coverage-tree");tree.setAttribute("role","treegrid");tree.setAttribute("aria-label","Coverage by scope");
  const head=el("div","coverage-tree-head");head.setAttribute("role","row");tree.appendChild(head);
  const rows=el("div","coverage-tree-rows");rows.setAttribute("role","rowgroup");tree.appendChild(rows);
  const overview=el("div","coverage-scope-overview"), filter=el("div","coverage-tree-filter");
  treePane.appendChild(overview);treePane.appendChild(tree);
  const visible=()=>{
    const list=[], walk=(node,depth)=>{
      list.push({node,depth});
      if(expanded.has(node))for(const child of coverageSorted((node.children || []).filter(child=>coverageInBand(child,band)),sort)){parents.set(child,node);walk(child,depth+1);}
    };
    walk(root,0);return list;
  };
  const select=node=>{
    selected=node;
    buildCoverageScope(node,chooseBand,band,overview);
    pane.replaceChildren(buildScopeReview(node,band,statementIndex));
    pane.scrollTop=0;
  };
  const chooseBand=next=>{
    band=next && !(band?.from===next.from && band?.key===next.key) ? next : null;
    filter.replaceChildren();
    if(band){
      filter.appendChild(coverageText("span","coverage-caption","Filtered to"));filter.appendChild(coverageText("span","coverage-tree-filter-label",band.label));
      const clear=coverageText("button","","Clear filter");clear.type="button";clear.addEventListener("click",()=>chooseBand(null));filter.appendChild(clear);
      treePane.replaceChildren(overview,filter,tree);
    }
    else treePane.replaceChildren(overview,tree);
    select(selected);renderRows();
    overview.querySelector?.(".coverage-flow-link[aria-pressed=true]")?.focus();
  };
  const toggle=node=>{if(expanded.has(node))expanded.delete(node);else expanded.add(node);};
  const renderHead=()=>{
    head.replaceChildren();
    for(const column of coverageColumns()){
      const cell=el("div","coverage-tree-heading coverage-cell-"+column.key), button=coverageText("button","",column.label);
      cell.setAttribute("role","columnheader");button.type="button";
      cell.setAttribute("aria-sort",sort.key!==column.key ? "none" : sort.direction===1 ? "ascending" : "descending");
      button.addEventListener("click",()=>{
        if(sort.key===column.key)sort.direction=-sort.direction;else {sort.key=column.key;sort.direction=column.direction;}
        renderHead();renderRows();
      });
      cell.appendChild(button);head.appendChild(cell);
    }
  };
  const renderRows=()=>{
    const list=visible();rows.replaceChildren();
    list.forEach(({node,depth},index)=>{
      const row=el("div","coverage-row"), hasChildren=(node.children || []).length>0, active=node===selected;
      row.setAttribute("role","row");row.setAttribute("aria-level",String(depth+1));
      row.setAttribute("aria-selected",String(active));row.setAttribute("tabindex",active ? "0" : "-1");
      if(hasChildren)row.setAttribute("aria-expanded",String(expanded.has(node)));
      row.title=coverageRowTitle(node);
      const name=el("div","coverage-cell coverage-cell-name");name.setAttribute("role","gridcell");name.style.setProperty("--depth",depth);
      const marker=coverageText("span","coverage-toggle",hasChildren ? (expanded.has(node) ? "▾" : "▸") : "");
      marker.setAttribute("aria-hidden","true");
      if(hasChildren)marker.addEventListener("click",event=>{event?.stopPropagation();toggle(node);renderRows();});
      name.appendChild(marker);name.appendChild(coverageText("span","coverage-row-name",coverageNodeName(node)));row.appendChild(name);
      const counts=coverageCounts(node,4), logic=el("div","coverage-cell coverage-cell-logic");logic.setAttribute("role","gridcell");
      const measurable=coverageMeasurable(counts);
      if(measurable)logic.appendChild(coverageLogicBar(counts));
      logic.appendChild(coverageText("span","coverage-row-score",measurable ? (counts.covered || 0)+"/"+measurable : "—"));
      row.appendChild(logic);
      for(const [key,value] of [["missed",counts.uncovered],["partial",counts.partial]]){
        const cell=coverageText("div","coverage-cell coverage-cell-number coverage-cell-"+key,value ? String(value) : "—");cell.setAttribute("role","gridcell");row.appendChild(cell);
      }
      const move=target=>{if(target){select(target);focusPending=true;renderRows();}};
      row.addEventListener("click",()=>{if(node!==selected){select(node);renderRows();}});
      row.addEventListener("keydown",event=>{
        const key=event.key;
        if(key==="ArrowDown")move(list[index+1]?.node);
        else if(key==="ArrowUp")move(list[index-1]?.node);
        else if(key==="Home")move(list[0].node);
        else if(key==="End")move(list[list.length-1].node);
        else if(key==="ArrowRight"){if(!hasChildren)return;if(expanded.has(node))move(list[index+1].node);else {toggle(node);focusPending=true;renderRows();}}
        else if(key==="ArrowLeft"){if(hasChildren && expanded.has(node)){toggle(node);focusPending=true;renderRows();}else if(parents.has(node))move(parents.get(node));else return;}
        else if(key==="Enter" || key===" "){if(!hasChildren)return;toggle(node);focusPending=true;renderRows();}
        else return;
        event.preventDefault();
      });
      rows.appendChild(row);
      if(active && focusPending){focusPending=false;row.focus();}
    });
  };
  section.addEventListener("coverage-scope",event=>{
    const node=event.detail==null?root:root.children.find(child=>child.name===event.detail);
    if(!node)return;
    if(band)chooseBand(null);
    expanded.add(root);select(node);focusPending=true;renderRows();
  });
  renderHead();select(root);renderRows();
  return section;
}
