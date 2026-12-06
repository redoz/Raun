    const COVERAGE_KINDS = ["Argument checks", "Error handling", "Null propagation", "Logging", "Logic"];
    const COVERAGE_OUTCOMES = [{key:"covered",label:"Covered"},{key:"partial",label:"Partly covered"},{key:"uncovered",label:"Not covered"},{key:"unknown",label:"Can't tell"}];
    const COVERAGE_REASONS = {
      "condition-true":"The condition was only observed to be true in this run.",
      "condition-false":"The condition was only observed to be false in this run.",
      "value-present":"The value was non-null each time. The fallback was never used.",
      "fallback-used":"Only the null path was taken. The fallback was evaluated.",
      "helper-returned":"The guard returned normally. No throw was recorded.",
      "helper-threw":"The guard threw. No normal return was recorded.",
      "rhs-entered":"The right operand was evaluated. The short-circuit path was not taken.",
      "rhs-bypassed":"The right operand was bypassed every time. It was never evaluated.",
      expression:"Execution evidence for expressions such as ??, ?. and &&. Coverage cannot distinguish their individual paths, so reaching an expression does not prove every path was tested.",
      filter:"The exception filter ran. Its true and false outcomes cannot be determined from this coverage data.",
      "shared-range":"Several branches share this source range, so partial execution cannot be attributed to this one.",
      unresolved:"Execution data can exist without identifying every path. Implicit fallthrough paths and ambiguous sequence points cannot prove which outcome ran. Missing or mismatched source/build evidence can also prevent measurement. These branches are neither counted as tested nor missed.",
      library:"The check runs inside a .NET library rather than your source. The report can identify the check, but cannot measure whether it rejected an argument.",
      untriggered:"The check ran, but its throw never ran: no test gave it input it rejects. Passing valid input alone does not test a check."
    };
    function coverageMeasurable(counts){
      const c=counts || {};
      return (c.covered || 0)+(c.partial || 0)+(c.uncovered || 0);
    }
    function coverageOutcomeLabel(key){
      return COVERAGE_OUTCOMES.find(outcome=>outcome.key===key)?.label ?? "Can't tell";
    }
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

    function coverageText(tag, cls, text){
      const node = el(tag, cls);
      node.textContent = text;
      return node;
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
    function coverageSourceLine(source,selection){
      const branch=(source.branches || []).find(branch=>!selection || ("kind:"+branch.category===selection.from && branch.outcome===selection.key));
      return source.startLine+(branch ? source.text.slice(0,branch.start).split(/\r\n|\r|\n/).length-1 : 0);
    }
    function hiddenFlowStep(step){
      return Boolean((step.isBranchBinding || step.isValueMerge || step.isGroupArray) && step.status!=="failed");
    }
    function stepStatusClass(step){
      return ["passed","failed","not-taken"].includes(step.status)?step.status:"skipped";
    }
    function statementScenario({test,name,steps}){
      function marker(status){
        const mark=el("span","scenario-status "+status);
        mark.setAttribute("role","img");mark.setAttribute("aria-label",status);
        return mark;
      }
      const section=el("section"), heading=el("div","statement-scenario"),link=coverageText("a","statement-name",name);
      link.title=name;
      link.href="#"+encodeURIComponent("scenario-"+test.scenarioId);
      link.onclick=()=>{if(location.hash===link.hash)followScenarioLink();};
      heading.appendChild(marker(test.status));heading.appendChild(link);section.appendChild(heading);
      let omitted=0;
      function flushGap(){
        if(omitted)section.appendChild(coverageText("div","statement-gap",omitted+(omitted===1?" step omitted":" steps omitted")));
        omitted=0;
      }
      for(const step of test.steps){
        if(!steps.has(step)){
          if(!hiddenFlowStep(step))omitted++;
          continue;
        }
        flushGap();
        const row=el("div","statement-step");
        row.appendChild(marker(stepStatusClass(step)));
        const label=coverageText("span","statement-name",step.displayName);
        label.title=step.displayName;row.appendChild(label);section.appendChild(row);
      }
      if(steps.size===1 && steps.has(undefined))omitted=0;
      flushGap();
      if(steps.has(undefined))section.appendChild(coverageText("small","","Step unknown"));
      return section;
    }
    function statementPopover(panel){
      const popup=el("aside","statement-popover");
      popup.setAttribute("popover","auto");popup.setAttribute("role","dialog");
      popup.setAttribute("aria-label","Statement coverage");
      panel.appendChild(popup);
      const tip=el("button","statement-count");
      tip.type="button";tip.setAttribute("popover","auto");tip.setAttribute("aria-haspopup","dialog");
      panel.appendChild(tip);
      let timer,activeNodes=[];
      function clearPath(){for(const item of activeNodes)item.classList.remove("coverage-path-active");activeNodes=[];}
      popup.ontoggle=tip.ontoggle=()=>{if(!popup.matches(":popover-open") && !tip.matches(":popover-open"))clearPath();};
      const cancel=()=>clearTimeout(timer);
      const leave=()=>{cancel();timer=setTimeout(()=>tip.hidePopover(),250);};
      tip.onpointerenter=cancel;tip.onpointerleave=leave;
      return (node,statement,branches,part,pathNodes,hits,count)=>{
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
          const heading=statementHeading(statement,hits,part);
          popup.replaceChildren(coverageText("strong","",heading));
          for(const owner of statement?.tests || [])popup.appendChild(statementScenario(owner));
          const shown=new Set();
          for(const branch of branches){
            const key=[branch.category,branch.outcome,branch.reason].join(":");
            if(shown.has(key))continue;
            shown.add(key);
            const section=el("section"),head=el("div","statement-branch-head");
            head.appendChild(coverageText("span","",part?.label || coverageKindLabel(branch.category)));
            head.appendChild(coverageText("span","statement-grade",part?.judgment || coverageOutcomeLabel(branch.outcome)));
            section.appendChild(head);
            if((!part || part.label==="Condition") && COVERAGE_REASONS[branch.reason])section.appendChild(coverageText("p","statement-explanation",COVERAGE_REASONS[branch.reason]));
            popup.appendChild(section);
          }
          for(const note of [statement?.tests.length>0 && statement.unattributed && "Some hits had no matching scenario span.",statement?.partial && "Capture incomplete."]){
            if(note)popup.appendChild(coverageText("small","",note));
          }
          popup.showPopover();
          position(popup,event);
          popup.querySelector("a")?.focus({preventScroll:true});
        }
        node.onpointerenter=event=>{
          if(document.querySelector(".statement-popover:popover-open"))return;
          highlight();
          tip.textContent=statementCount(statement,hits,count,part)+" · Details";
          tip.onclick=show;tip.showPopover();position(tip,event);
        };
        node.onpointerleave=leave;
        node.onclick=show;
        node.onkeydown=event=>{if(event.key==="Enter" || event.key===" "){event.preventDefault();node.click();}};
      };
    }
    function statementCount(statement,hits,count,part){
      const minimum=statement?.minimum || 0;
      if(Number.isSafeInteger(count) && count>=minimum)return count+" execution"+(count===1?"":"s");
      if(minimum || hits.includes("executed")){
        const n=Math.max(minimum,1);
        return "At least "+n+" execution"+(n===1?"":"s");
      }
      if(hits.includes("missed") && !hits.includes("partial"))return "0 executions";
      return part?.judgment || "Count not measured";
    }
    function statementHeading(statement,hits,part){
      if(statement?.tests.length)return "Hit by";
      if(statement?.unattributed || hits.includes("executed"))return "Executed · no matching scenario span";
      if(hits.includes("partial"))return "Partly executed range · no scenario attribution";
      if(hits.includes("missed") || part?.judgment==="Not taken")return "No recorded hits";
      return "No scenario attribution";
    }
    function buildCoverageSource(sources, selection, findStatements, traceOnly=false,hunkLabel){
      const panel=el("section","coverage-source");
      if(selection)panel.classList.add("coverage-filtered");
      const bindPopover=statementPopover(panel);
      if(!hunkLabel){
        panel.appendChild(coverageText("h3","coverage-family",traceOnly ? "Source" : "Branch source snippets"));
        panel.appendChild(coverageText("p","coverage-caption","Underlines: green = executed, red = missed. A split green/red gutter mark indicates mixed or partial coverage. Hover for details."));
      }
      if (!sources.length){panel.appendChild(coverageText("p","coverage-caption","Source was not captured for this method."));return panel;}
      for (const source of sources){
        const statements=findStatements?.(source);
        const pathNodes=new Map();
        const paths=(source.branches || []).flatMap(branch=>(branch.parts || []).flatMap(part=>{
          pathNodes.set(part,[]);
          return part.ranges.map(range=>({...range,part,branch}));
        })).sort((a,b)=>a.branch.length-b.branch.length);
        const missedLines=new Set(source.notExecutedLines || []);
        const focusLine=coverageSourceLine(source,selection);
        const location=coverageText("p","coverage-source-path",hunkLabel?hunkLabel(source):source.path.split(/[\\/]/).slice(-2).join("/")+":"+coverageSourceLine(source,selection));location.title=source.path;panel.appendChild(location);
        const code=el("div","coverage-source-code"), parts=source.text.split(/(\r\n|\r|\n)/);
        const lineOffsets=[0];
        for(let i=1;i<parts.length;i+=2)lineOffsets.push(lineOffsets.at(-1)+parts[i-1].length+parts[i].length);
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
          const spans=statements?.get(source.startLine-1+index/2) || [];
          for(const span of spans)boundaries.push(offset+span.start,offset+span.end);
          for (const range of [...lineTokens,...ranges,...matches,...linePaths]) boundaries.push(Math.max(offset,range.start),Math.min(end,range.start+range.length));
          const cuts=[...new Set(boundaries)].sort((a,b)=>a-b);
          const lineStates=new Set();
          for (let c=0;c<cuts.length-1;c++){
            const start=cuts[c], finish=cuts[c+1];if (finish<=start) continue;
            const token=lineTokens.find(token=>token.start<=start && token.start+token.length>=finish);
            const kind=token && ["keyword","number","string","comment"].includes(token.kind) ? token.kind : "plain";
            const textNode=coverageText("span","coverage-syntax-"+kind,source.text.slice(start,finish));
            const path=linePaths.find(path=>path.start<=start && path.start+path.length>=finish);
            // A hit on an enclosing expression cannot be attributed to an individual arm.
            const statement=spans.find(s=>{
              if(offset+s.start>start || offset+s.end<finish)return false;
              if(!path || !s.probe)return true;
              const first=lineOffsets[s.probe.line-source.startLine+1]+s.probe.column;
              const last=lineOffsets[s.probe.endLine-source.startLine+1]+s.probe.endColumn;
              return first>=path.part.ranges[0].start && last<=path.part.ranges.at(-1).start+path.part.ranges.at(-1).length;
            });
            const covering=ranges.filter(range=>range.start<=start && range.start+range.length>=finish);
            const preciseLength=Math.min(...covering.map(range=>range.length));
            const precise=covering.filter(range=>range.length===preciseLength);
            const hits=precise.map(range=>range.state);
            let rendered=textNode;
            if(traceOnly && statement && (statement.hit || !statement.partial))hits.push(statement.hit?"executed":"missed");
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
            if(statement || path || hits.length){
              if(statement)textNode.setAttribute("data-statement-hit","");
              if(path){pathNodes.get(path.part).push(textNode);textNode.setAttribute("data-coverage-part",path.part.label);}
              textNode.title=""; // Suppress inherited native tooltips on the source line.
              textNode.setAttribute("role","button");
              textNode.setAttribute("aria-haspopup","dialog");
              textNode.setAttribute("aria-label",[textNode.textContent,path && path.part.label+": "+path.part.judgment,statement?.title].filter(Boolean).join(" - "));
              if(start===offset+statement?.start || (path && pathNodes.get(path.part).length===1) || (!path && !statement && start===precise[0]?.start))textNode.tabIndex=0;
              bindPopover(textNode,statement,path?[path.branch]:references.filter(branch=>!branch.parts?.length && branch.start<finish && branch.start+branch.length>start),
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
    function coverageMethodName(method){
      return method.signature==="<top-level-statements-entry-point>" ? "Top-level code" : method.signature.replace(/\(.+\)$/, "(…)");
    }
    function coverageNodeName(node){
      return node.level==="method" ? coverageMethodName({signature:node.name}) : node.name;
    }
    function coverageKindLabel(key){
      return key==null ? "Unclassified" : COVERAGE_KINDS[key];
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
    function indexStatementCoverage(resources, scenarios){
      const activities=new Map(), scenarioByTrace=new Map(), stepBySpan=new Map(), files=new Map(), diagnostics=[];
      const key=(trace,span)=>trace+":"+span;
      for(const scenario of scenarios){
        for(const step of scenario.steps){
          if(step.traceId)scenarioByTrace.set(step.traceId,scenario);
          if(step.traceId && step.spanId)stepBySpan.set(key(step.traceId,step.spanId),step);
        }
      }
      for(const {resource,snapshot,diagnostic} of resources){
        if(diagnostic)diagnostics.push(resource+": "+diagnostic);
        for(const message of snapshot?.diagnostics || [])diagnostics.push(resource+": "+message);
        for(const a of snapshot?.activities || []){
          const id=key(a.trace,a.span);
          activities.set(id,a);
        }
      }
      function ancestry(trace,span){
        const path=new Set();
        let step=null, id=key(trace,span);
        while(!path.has(id)){
          path.add(id);
          if(!step)step=stepBySpan.get(id);
          const a=activities.get(id);
          if(!a)break;
          id=key(trace,a.parent);
        }
        return {scenario:scenarioByTrace.get(trace),step};
      }
      for(const {resource,snapshot} of resources){
        if(!snapshot)continue;
        const methods=new Map();
        const assemblies=new Map(snapshot.methods.map(m=>[m.module,m.assembly]));
        for(const source of snapshot.sources){
          const id=key(source.module,source.path);
          if(!files.has(id))files.set(id,{assembly:assemblies.get(source.module),path:source.path,text:source.text,
            lines:source.text.split(/\r\n|\n|\r/),ranges:new Map(),byLine:new Map()});
        }
        for(const method of snapshot.methods){
          const positions=method.spans.map((s,i)=>{
            // The declaration probe is not evidence that every statement in the method ran.
            if(i===0)return null;
            const file=files.get(key(method.module,s.path));
            if(!file || s.endLine>=file.lines.length)return null;
            const id=[s.line,s.column,s.endLine,s.endColumn].join(":");
            if(!file.ranges.has(id))file.ranges.set(id,{s,owners:new Map(),contexts:new Set(),unattributed:false});
            return file.ranges.get(id);
          });
          methods.set(key(method.module,method.method),positions);
        }
        for(const hit of snapshot.hits){
          const positions=methods.get(key(hit.module,hit.method));
          const owner=ancestry(hit.trace,hit.span);
          for(const i of hit.indices){
            const range=positions?.[i];
            if(!range)continue;
            range.contexts.add(key(hit.trace,hit.span));
            if(!owner.scenario){range.unattributed=true;continue;}
            if(!range.owners.has(owner.scenario))range.owners.set(owner.scenario,new Set());
            range.owners.get(owner.scenario).add(owner.step || undefined);
          }
        }
      }
      const names=new Set(), duplicates=new Set();
      for(const scenario of scenarios){
        if(names.has(scenario.displayName))duplicates.add(scenario.displayName);
        names.add(scenario.displayName);
      }
      for(const file of files.values()){
        // Innermost compiler span wins when an expression contains another instrumented body.
        const ranges=[...file.ranges.values()].sort(({s:a},{s:b})=>
          b.line-a.line || b.column-a.column || a.endLine-b.endLine || a.endColumn-b.endColumn);
        for(const {s,owners,contexts,unattributed} of ranges){
          const labels=[];
          const tests=[];
          for(const [test,steps] of owners){
            const name=duplicates.has(test.displayName)?test.displayName+" · "+test.scenarioId:test.displayName;
            tests.push({test,name,steps});
            const names=test.steps.filter(step=>steps.has(step)).map(step=>step.displayName);
            if(steps.has(undefined))names.push("Step unknown");
            labels.push(name+" - "+names.join("; "));
          }
          labels.sort();
          tests.sort((a,b)=>a.name.localeCompare(b.name));
          if(unattributed)labels.push("Unattributed work");
          const partial=diagnostics.length!==0;
          const title=(labels.length?"Hit by:\n"+labels.join("\n"):"No attributed test observed.")+(partial?"\nCapture incomplete.":"");
          for(let line=s.line;line<=s.endLine;line++){
            const start=line===s.line?s.column:0,end=line===s.endLine?s.endColumn:file.lines[line].length;
            if(start<0 || end>file.lines[line].length || start>=end)continue;
            if(!file.byLine.has(line))file.byLine.set(line,[]);
            file.byLine.get(line).push({start,end,probe:s,title,tests,minimum:contexts.size,unattributed,hit:owners.size>0 || unattributed,partial});
          }
        }
      }
      return {files:[...files.values()],diagnostics};
    }
    function statementSourceReport(index){
      const section=el("section","coverage-section");
      for(const diagnostic of index.diagnostics)section.appendChild(coverageText("p","coverage-warning",diagnostic));
      if(!index.files.length){section.appendChild(coverageText("p","coverage-caption","No verified statement source available."));return section;}
      const picker=el("select"), pane=el("div","coverage-preview-content");
      picker.setAttribute("aria-label","Source file");
      for(const file of index.files)picker.appendChild(new Option(file.assembly+" · "+file.path));
      function show(){
        const file=index.files[picker.selectedIndex];
        pane.replaceChildren(buildCoverageSource([{path:file.path,startLine:1,text:file.text}],null,()=>file.byLine,true));
      }
      section.append(picker,pane);picker.onchange=show;show();return section;
    }
    function statementLines(index,assembly,source){
      if(!index)return undefined;
      const parts=source.text.split(/\r\n|\n|\r/), first=source.startLine-1;
      const matches=index.files.filter(f=>f.assembly===assembly && f.path.replaceAll("\\","/")===source.path.replaceAll("\\","/") &&
        parts.every((line,i)=>line===f.lines[first+i]));
      // A stale snippet or ambiguous build must not display another binary's attribution.
      return matches.length===1 ? matches[0].byLine : undefined;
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

