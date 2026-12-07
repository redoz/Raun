// Covered source: outcome wording, highlighted code, details of a measured range.

const COVERAGE_KINDS = ["Argument checks", "Error handling", "Null propagation", "Logging", "Logic"];
const COVERAGE_OUTCOMES = [{key:"covered",label:"Covered"},{key:"partial",label:"Partly covered"},{key:"uncovered",label:"Not covered"},{key:"unknown",label:"Can't tell"}];
const COVERAGE_REASONS = {
  "condition-true":"The condition was only observed to be true in this run.",
  "condition-false":"The condition was only observed to be false in this run.",
  expression:"Execution evidence for expressions such as ??, ?. and &&. Coverage cannot distinguish their individual paths, so reaching an expression does not prove every path was tested.",
  filter:"The exception filter ran. Its true and false outcomes cannot be determined from this coverage data.",
  "shared-range":"Several branches share this source range, so partial execution cannot be attributed to this one.",
  unresolved:"Execution data can exist without identifying every path. Implicit fallthrough paths and ambiguous sequence points cannot prove which outcome ran. Missing or mismatched source/build evidence can also prevent measurement. These branches are neither counted as tested nor missed.",
  library:"The check runs inside a .NET library rather than your source. The report can identify the check, but cannot measure whether it rejected an argument.",
  untriggered:"The check ran, but its throw never ran: no test gave it input it rejects. Passing valid input alone does not test a check."
};

function coverageOutcomeLabel(key){
  return COVERAGE_OUTCOMES.find(outcome=>outcome.key===key)?.label ?? "Can't tell";
}

function coverageSourceLine(source,selection){
  const branch=(source.branches || []).find(branch=>!selection || ("kind:"+branch.category===selection.from && branch.outcome===selection.key));
  return source.startLine+(branch ? source.text.slice(0,branch.start).split(/\r\n|\r|\n/).length-1 : 0);
}

function coveragePopover(panel){
  const popup=el("aside","coverage-popover");
  popup.setAttribute("popover","auto");popup.setAttribute("role","dialog");
  popup.setAttribute("aria-label","Coverage details");
  panel.appendChild(popup);
  const tip=el("button","coverage-count");
  tip.type="button";tip.setAttribute("popover","auto");tip.setAttribute("aria-haspopup","dialog");
  panel.appendChild(tip);
  let timer,activeNodes=[];
  function clearPath(){for(const item of activeNodes)item.classList.remove("coverage-path-active");activeNodes=[];}
  popup.ontoggle=tip.ontoggle=()=>{if(!popup.matches(":popover-open") && !tip.matches(":popover-open"))clearPath();};
  const cancel=()=>clearTimeout(timer);
  const leave=()=>{cancel();timer=setTimeout(()=>tip.hidePopover(),250);};
  tip.onpointerenter=cancel;tip.onpointerleave=leave;
  return (node,branches,part,pathNodes,hits,count)=>{
    function highlight(){
      cancel();
      clearPath();
      activeNodes=pathNodes || [];
      for(const item of activeNodes)item.classList.add("coverage-path-active");
    }
    function position(box,event){
      const rect=node.getBoundingClientRect(), left=event.clientX || rect.left;
      box.style.left=Math.max(8,Math.min(left,innerWidth-box.offsetWidth-8))+"px";
      box.style.top=Math.max(8,rect.bottom+box.offsetHeight+6<=innerHeight?rect.bottom+4:rect.top-box.offsetHeight-4)+"px";
    }
    function show(event){
      highlight();
      tip.hidePopover();
      popup.replaceChildren(coverageText("strong","",executionHeading(hits,part)));
      const shown=new Set();
      for(const branch of branches){
        const key=[branch.category,branch.outcome,branch.reason].join(":");
        if(shown.has(key))continue;
        shown.add(key);
        const section=el("section"),head=el("div","coverage-branch-head");
        head.appendChild(coverageText("span","",part?.label || coverageKindLabel(branch.category)));
        head.appendChild(coverageText("span","coverage-grade",part?.judgment || coverageOutcomeLabel(branch.outcome)));
        section.appendChild(head);
        if((!part || part.label==="Condition") && COVERAGE_REASONS[branch.reason])section.appendChild(coverageText("p","coverage-explanation",COVERAGE_REASONS[branch.reason]));
        popup.appendChild(section);
      }
      popup.showPopover();
      position(popup,event);
    }
    node.onpointerenter=event=>{
      if(document.querySelector(".coverage-popover:popover-open"))return;
      highlight();
      tip.textContent=executionCount(hits,count,part)+" · Details";
      tip.onclick=show;tip.showPopover();position(tip,event);
    };
    node.onpointerleave=leave;
    node.onclick=show;
    node.onkeydown=event=>{if(event.key==="Enter" || event.key===" "){event.preventDefault();node.click();}};
  };
}

function executionCount(hits,count,part){
  if(Number.isSafeInteger(count))return count+" execution"+(count===1?"":"s");
  if(hits.includes("executed"))return "At least 1 execution";
  if(hits.includes("missed") && !hits.includes("partial"))return "0 executions";
  return part?.judgment || "Count not measured";
}

function executionHeading(hits,part){
  if(hits.includes("executed"))return "Executed";
  if(hits.includes("partial"))return "Partly executed range";
  if(hits.includes("missed") || part?.judgment==="Not taken")return "Not executed";
  return "Not measured";
}

function buildCoverageSource(sources, selection, hunkLabel){
  const panel=el("section","coverage-source");
  if(selection)panel.classList.add("coverage-filtered");
  const bindPopover=coveragePopover(panel);
  if(!hunkLabel){
    panel.appendChild(coverageText("h3","coverage-family","Branch source snippets"));
    panel.appendChild(coverageText("p","coverage-caption","Underlines: green = executed, red = missed. An amber gutter mark indicates mixed or partial coverage. Hover for details."));
  }
  if (!sources.length){panel.appendChild(coverageText("p","coverage-caption","Source was not captured for this method."));return panel;}
  for (const source of sources){
    const pathNodes=new Map();
    const paths=(source.branches || []).flatMap(branch=>(branch.parts || []).flatMap(part=>{
      pathNodes.set(part,[]);
      return part.ranges.map(range=>({...range,part,branch}));
    })).sort((a,b)=>a.branch.length-b.branch.length);
    const missedLines=new Set(source.notExecutedLines || []);
    const focusLine=coverageSourceLine(source,selection);
    const location=coverageText("p","coverage-source-path",hunkLabel?hunkLabel(source):source.path.split(/[\\/]/).slice(-2).join("/")+":"+coverageSourceLine(source,selection));location.title=source.path;panel.appendChild(location);
    const code=el("div","coverage-source-code"), parts=source.text.split(/(\r\n|\r|\n)/);
    let offset=0, tokenIndex=0;
    for (let index=0;index<parts.length;index+=2){
      const text=parts[index], end=offset+text.length;
      const references=(source.branches || []).filter(branch=>branch.start<end && branch.start+branch.length>offset);
      const matches=references.filter(branch=>!selection || ("kind:"+branch.category===selection.from && branch.outcome===selection.key));
      const line=el("div","coverage-source-line"+(matches.length ? " coverage-source-match" : "")+(missedLines.has(source.startLine+index/2) ? " coverage-source-missed" : ""));
      line.setAttribute("data-source-line",String(source.startLine+index/2));
      if (matches.length && source.startLine+index/2===focusLine) line.setAttribute("data-coverage-focus","true");
      if (references.length) line.title=[...new Set(references.map(branch=>coverageKindLabel(branch.category)+" → "+coverageOutcomeLabel(branch.outcome)
        +(COVERAGE_REASONS[branch.reason] ? ": "+COVERAGE_REASONS[branch.reason] : "")))].join("\n");
      if (missedLines.has(source.startLine+index/2)) line.title=(line.title ? line.title+"; " : "")+"Not executed";
      const number=coverageText("span","coverage-source-number",String(source.startLine+index/2));
      line.appendChild(number);
      const content=el("code"), tokens=source.tokens || [];
      while (tokenIndex<tokens.length && tokens[tokenIndex].start+tokens[tokenIndex].length<=offset) tokenIndex++;
      const lineTokens=[];
      for (let t=tokenIndex;t<tokens.length && tokens[t].start<end;t++) lineTokens.push(tokens[t]);
      const ranges=(source.execution || []).filter(range=>range.start<end && range.start+range.length>offset);
      const partialRanges=ranges.filter(range=>range.state==="partial" && range.start>=offset);
      const extents=new Set();
      if(partialRanges.length){
        number.setAttribute("data-partial-range","");
        number.title=partialRanges.map(range=>{
          const last=source.startLine+index/2+source.text.slice(range.start,range.start+range.length).split(/\r\n|\r|\n/).length-1;
          if(last>source.startLine+index/2)extents.add("lines "+number.textContent+"–"+last);
          return "Partly covered range starting here (line "+number.textContent+(last===Number(number.textContent)?"":"–"+last)+").";
        }).join("\n");
      }
      const boundaries=[offset,end];
      const linePaths=paths.filter(path=>path.start<end && path.start+path.length>offset);
      const partialCondition=linePaths.find(path=>path.start>=offset && path.part.label==="Condition" &&
        path.branch.outcome==="partial" && ["True only","False only"].includes(path.part.judgment));
      if(partialCondition){
        number.setAttribute("data-partial-range","");
        number.title=[number.title,"Condition: "+partialCondition.part.judgment].filter(Boolean).join("\n");
      }
      for (const range of [...lineTokens,...ranges,...matches,...linePaths]) boundaries.push(Math.max(offset,range.start),Math.min(end,range.start+range.length));
      const cuts=[...new Set(boundaries)].sort((a,b)=>a-b);
      const lineStates=new Set();
      for (let c=0;c<cuts.length-1;c++){
        const start=cuts[c], finish=cuts[c+1];if (finish<=start) continue;
        const token=lineTokens.find(token=>token.start<=start && token.start+token.length>=finish);
        const kind=token && ["keyword","number","string","comment"].includes(token.kind) ? token.kind : "plain";
        const textNode=coverageText("span","coverage-syntax-"+kind,source.text.slice(start,finish));
        const path=linePaths.find(path=>path.start<=start && path.start+path.length>=finish);
        const covering=ranges.filter(range=>range.start<=start && range.start+range.length>=finish);
        const preciseLength=Math.min(...covering.map(range=>range.length));
        const precise=covering.filter(range=>range.length===preciseLength);
        const hits=precise.map(range=>range.state);
        let rendered=textNode;
        if (hits.length && kind!=="comment"){
          const state=hits.includes("partial") || (hits.includes("executed") && hits.includes("missed")) ? "partial" : hits.includes("executed") ? "executed" : "missed";
          if(textNode.textContent.trim())lineStates.add(state);
          if(state!=="partial"){
            const mark=el("span","coverage-execution-"+state);
            mark.title=state==="executed" ? "Executed" : "Not executed";
            mark.appendChild(textNode);rendered=mark;
          }
        }
        if (matches.some(branch=>branch.start<=start && branch.start+branch.length>=finish)){
          const target=el("span","coverage-branch-match");target.title="Referenced branch";
          target.appendChild(rendered);rendered=target;
        }
        if(path || hits.length){
          if(path){pathNodes.get(path.part).push(textNode);textNode.setAttribute("data-coverage-part",path.part.label);}
          textNode.title=""; // Suppress inherited native tooltips on the source line.
          textNode.setAttribute("role","button");
          textNode.setAttribute("aria-haspopup","dialog");
          textNode.setAttribute("aria-label",[textNode.textContent,path && path.part.label+": "+path.part.judgment].filter(Boolean).join(" - "));
          if((path && pathNodes.get(path.part).length===1) || (!path && start===precise[0]?.start))textNode.tabIndex=0;
          bindPopover(textNode,path?[path.branch]:references.filter(branch=>!branch.parts?.length && branch.start<finish && branch.start+branch.length>start),
            path?.part,path && pathNodes.get(path.part),hits,precise.length===1?precise[0].executionCount:null);
        }
        content.appendChild(rendered);
      }
      if(lineStates.size){
        const state=lineStates.size>1?"mixed":[...lineStates][0];
        line.setAttribute("data-execution",state);
        if(!number.title)number.title="Measured code: "+state;
      }
      line.appendChild(content);
      if(extents.size)line.appendChild(coverageText("span","coverage-range-label","Partly covered · "+[...extents].join(", ")));
      code.appendChild(line);offset=end+(parts[index+1]?.length || 0);
    }
    panel.appendChild(code);
    for (const branch of source.branches || []){
      if (!branch.pathHits?.length || (selection && ("kind:"+branch.category!==selection.from || branch.outcome!==selection.key))) continue;
      const total=branch.pathHits.reduce((sum,hits)=>sum+hits,0);
      const line=source.startLine+source.text.slice(0,branch.start).split(/\r\n|\r|\n/).length-1;
      panel.appendChild(coverageText("p","coverage-path-hits","Line "+line+" · Recorded paths: "+branch.pathHits.map(hits=>hits.toLocaleString("en-US")+"/"+total.toLocaleString("en-US")+" ("+(total ? (100*hits/total).toFixed(2)+"%" : "not evaluated")+")").join(" · ")));
    }
  }
  return panel;
}

function coverageKindLabel(key){
  return key==null ? "Unclassified" : COVERAGE_KINDS[key];
}

function matchesCoverageBand(source,band){
  return !band || (source.branches || []).some(branch=>"kind:"+branch.category===band.from && branch.outcome===band.key);
}

function fileReviewHunks(sources){
  const hunks=[];
  let hunk,starts,tokens,execution,branches,missed;
  function finish(){
    if(!hunk)return;
    hunk.tokens=[...tokens.values()].sort((a,b)=>a.start-b.start);
    hunk.execution=[...execution.values()];
    hunk.branches=[...branches.values()].sort((a,b)=>a.start-b.start);
    hunk.notExecutedLines=[...missed];
    hunk.endLine=hunk.startLine+starts.length-1;
    hunks.push(hunk);
  }
  for(const source of [...sources].sort((a,b)=>a.startLine-b.startLine)){
    let offset=hunk && starts[source.startLine-hunk.startLine];
    // Only combine excerpts whose shared text agrees. All offsets are UTF-16
    // positions in the original text, including both characters of CRLF.
    if(offset==null || !hunk.text.startsWith(source.text.slice(0,hunk.text.length-offset),offset)){
      finish();
      hunk={path:source.path,startLine:source.startLine,text:""};
      starts=[0];tokens=new Map();execution=new Map();branches=new Map();missed=new Set();offset=0;
    }
    const tail=source.text.slice(hunk.text.length-offset);
    for(const match of tail.matchAll(/\r\n|\r|\n/g))starts.push(hunk.text.length+match.index+match[0].length);
    hunk.text+=tail;
    const shift=range=>({...range,start:range.start+offset});
    for(const [items,target] of [[source.tokens,tokens],[source.execution,execution],[source.branches,branches]]){
      for(const item of items || []){
        const copy=shift(item);
        if(item.parts)copy.parts=item.parts.map(part=>({...part,ranges:part.ranges.map(shift)}));
        target.set(JSON.stringify(copy),copy);
      }
    }
    for(const line of source.notExecutedLines || [])missed.add(line);
  }
  finish();return hunks;
}
