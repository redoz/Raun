    // "12 lines · 3.4 KB": what the reader is about to open, since attachments start collapsed
    function attSize(value){
      const v = value == null ? "" : String(value);
      const lines = v === "" ? 0 : v.split("\n").length;
      const bytes = new Blob([v]).size;
      const size = bytes < 1024 ? bytes + " B" : (bytes / 1024).toFixed(1) + " KB";
      return lines + (lines === 1 ? " line" : " lines") + " · " + size;
    }

    function stepTitleHtml(step,sc){
      const phase=String(step.phase || "").toLowerCase();
      const builtin=["given","when","then"].includes(phase);
      const hue=Array.from(phase).reduce((hash,character)=>(hash*31+character.codePointAt(0))%360,0);
      const phaseStyle=builtin ? '' : ' style="color:light-dark(hsl('+hue+' 55% 38%),hsl('+hue+' 55% 65%))"';
      const message=step.titleMessage || {parts:[{text:step.displayName || ""}]};
      const parts=message.parts || [{text:message.text || step.displayName || ""}];
      let first=true;
      return parts.map(part=>{
        const text=String(part.text || ""), trimmed=text.trimStart(), prefix=trimmed.slice(0,phase.length);
        const matches=!step.isLifecycle && first && !part.resourceId && phase && prefix.toLowerCase()===phase && (!trimmed[phase.length] || /\s/.test(trimmed[phase.length]));
        if(text.trim())first=false;
        if(matches){
          const whitespace=text.slice(0,text.length-trimmed.length),suffix={...part,text:trimmed.slice(phase.length)};
          return esc(whitespace)+'<span class="'+(builtin ? 'phase-'+phase : 'phase-custom')+'"'+phaseStyle+'>'+esc(prefix)+'</span>'+messageHtml({parts:[suffix]},sc);
        }
        return messageHtml({parts:[part]},sc);
      }).join("");
    }
    function ifTitleMessage(step){
      const message=step.titleMessage || {parts:[{text:step.displayName || ""}]};
      const phase=String(step.phase || ""),original=message.parts || [{text:message.text || step.displayName || ""}];
      if(original.find(part=>part.resourceId || String(part.text || "").trim())?.resourceId){
        const parts=[{text:'If '},...original];return {text:parts.map(part=>part.text || '').join(''),parts};
      }
      let prefixed=false;
      const parts=original.map(part=>{
        if(prefixed || part.resourceId || !String(part.text || "").trim())return part;
        prefixed=true;
        const text=String(part.text),trimmed=text.trimStart(),whitespace=text.slice(0,text.length-trimmed.length);
        const matches=phase && trimmed.slice(0,phase.length).toLowerCase()===phase.toLowerCase() && (!trimmed[phase.length] || /\s/.test(trimmed[phase.length]));
        const title=matches ? 'If'+trimmed.slice(phase.length) : /^If(?=\s|$)/i.test(trimmed) ? trimmed : 'If '+trimmed;
        return {...part,text:whitespace+title};
      });
      if(!prefixed)parts.unshift({text:'If '});
      return {text:parts.map(part=>part.text || '').join(''),parts};
    }
    // Only simplify unambiguous declaration patterns. Keep complex patterns intact.
    function readableBranch(condition,arm){
      const source=condition?.arms?.[arm] || '';
      if(source==='else' || source==='default')return 'Otherwise';
      if(source==='if')return 'If '+String(condition.displayName).replace(/^(Given|When|Then)\s+/i,'');
      if(source.startsWith('if '))return 'If '+source.slice(3);
      const pattern=source.replace(/^(case|is)\s+/,'');
      const declaration=pattern.match(/^((?:global::)?[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\s+@?[A-Za-z_]\w*$/);
      const keywords=new Set(['not','and','or','true','false','null','var']);
      const label=declaration && !keywords.has(declaration[1]) ? declaration[1] : pattern;
      if(source.startsWith('is '))return 'Matches '+label;
      return label || (arm===-1 ? 'No matching outcome' : 'Branch '+(arm+1));
    }
    // Timing describes observed execution. Guard paths describe source control flow.
    // Timing bars help only when more than one visible step ran.
    function scenarioShowsTiming(sc){
      return sc.steps.filter(step=>!step.isLifecycle && !hiddenFlowStep(step)).length>1;
    }
    function bindScenarioFlow(drill,sc){
      const list=drill.querySelector('.step-list'),byIndex=new Map(sc.steps.map(step=>[step.index,step]));
      const rows=new Map(Array.from(list.children,row=>[row.dataset.step,row]));
      const scale=Math.max(1,Number.isFinite(sc.durationMs) ? sc.durationMs : 0,
        ...sc.steps.filter(step=>['passed','failed'].includes(step.status)).map(step=>
          Number.isFinite(step.offsetMs) && Number.isFinite(step.durationMs) ? Math.max(0,step.offsetMs)+Math.max(0,step.durationMs) : 0));
      const chevron='<span class="stw" aria-hidden="true"><svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M3 4.5 6 7.5 9 4.5"/></svg></span>';
      const showTiming=scenarioShowsTiming(sc);
      const conditionTitles=new Map(),integratedConditions=new Set();
      for(const step of sc.steps)if(step.arms?.some(arm=>arm==='if' || arm.startsWith('if '))){
        const message=ifTitleMessage(step),row=rows.get(step.stepId),title=row.querySelector('.dn');
        const html=stepTitleHtml({...step,phase:'',titleMessage:message,displayName:message.text},sc);
        title.innerHTML=['skipped','not-taken'].includes(step.status) ? '<s>'+html+'</s>' : html;
        conditionTitles.set(step.index,message.text);
      }
      const stack=[],branches=[];
      for(const step of sc.steps){
        const row=rows.get(step.stepId),guards=(step.guards || []).filter(guard=>byIndex.has(guard.conditionIndex));
        row.hidden=hiddenFlowStep(step);
        row.style.setProperty('--step-flow-depth',guards.length);
        let common=0;
        while(common<stack.length && common<guards.length && stack[common].condition===guards[common].conditionIndex && stack[common].arm===guards[common].arm)common++;
        stack.length=common;
        for(let depth=common;depth<guards.length;depth++){
          const guard=guards[depth],condition=byIndex.get(guard.conditionIndex);
          const section=el('section','flow-branch'),heading=el('div','flow-heading'),button=el('button','flow-toggle'),content=el('div','flow-content');
          section.dataset.condition=String(guard.conditionIndex);section.dataset.arm=String(guard.arm);
          section.style.setProperty('--flow-depth',depth);
          content.id='flow-branch-'+(++stepDetailSequence);button.type='button';button.setAttribute('aria-controls',content.id);
          button.innerHTML=chevron;
          button.appendChild(document.createTextNode(readableBranch(condition,guard.arm)));
          button.title=(condition.arms?.[guard.arm] || 'No matching arm')+' / '+condition.displayName;
          const integrated=conditionTitles.has(condition.index) && (condition.arms?.[guard.arm]==='if' || condition.arms?.[guard.arm]?.startsWith('if ')) && !integratedConditions.has(condition.index);
          if(integrated){
            integratedConditions.add(condition.index);section.classList.add('flow-integrated');
            const conditionRow=rows.get(condition.stepId),head=conditionRow.querySelector('.step-head'),title=head.querySelector('.dn');
            conditionRow.classList.add('flow-condition');
            button.classList.add('flow-condition-toggle');button.innerHTML=chevron;
            button.setAttribute('aria-label','Toggle branch: '+conditionTitles.get(condition.index));
            head.firstElementChild.replaceWith(button);
            section.appendChild(content);
          }else{heading.appendChild(button);section.append(heading,content);}
          section.flowToggle=button;
          (stack.at(-1)?.content || list).appendChild(section);
          const entry={condition:guard.conditionIndex,arm:guard.arm,section,button,content,integrated};
          stack.push(entry);branches.push(entry);
          button.addEventListener('click',()=>{content.hidden=!content.hidden;button.setAttribute('aria-expanded',String(!content.hidden));});
        }
        (stack.at(-1)?.content || list).appendChild(row);
      }
      const byId=new Map(sc.steps.map(step=>[step.stepId,step]));
      const finalArms=new Map(branches.map(branch=>[branch.condition,branch]));
      for(const branch of branches){
        branch.section.classList.toggle("flow-arm-continues",finalArms.get(branch.condition)!==branch);
        const members=Array.from(branch.content.querySelectorAll('.step-entry'),row=>byId.get(row.dataset.step));
        const notTaken=members.length>0 && members.every(step=>step.status==='not-taken');
        branch.content.hidden=notTaken;branch.button.setAttribute('aria-expanded',String(!notTaken));
        if(notTaken)(branch.integrated ? rows.get(byIndex.get(branch.condition).stepId).querySelector('.dn') : branch.button).appendChild(coverageText('span','flow-not-taken','not taken'));
      }
      const timedStep=step=>['passed','failed'].includes(step.status) && Number.isFinite(step.offsetMs) && Number.isFinite(step.durationMs);
      const end=step=>step.offsetMs+step.durationMs;
      const implicitTeardown=step=>step.isLifecycle && step.displayName==='Teardown' && !step.dependsOn?.length;
      const prerequisites=step=>{
        // Teardown is a scheduler barrier, with no explicit dependency edges in the report.
        if(implicitTeardown(step)){
          const ran=sc.steps.filter(s=>s!==step && timedStep(s) && !rows.get(s.stepId).hidden);
          const latest=Math.max(-Infinity,...ran.map(end));
          return ran.filter(s=>end(s)===latest);
        }
        const result=[],seen=new Set();
        const visit=index=>{
          if(seen.has(index))return;seen.add(index);
          const predecessor=byIndex.get(index);if(!predecessor)return;
          if(predecessor.isGroupArray && predecessor.status!=='failed'){
            // The array stands for the group: its prerequisites are the group's steps.
            for(const element of predecessor.dependsOn || [])visit(element);
          }else if(predecessor.isValueMerge && predecessor.status!=='failed'){
            for(const source of predecessor.dependsOn || []){
              const candidate=byIndex.get(source);
              if(candidate && candidate.status!=='not-taken')visit(source);
            }
          }else result.push(predecessor);
        };
        for(const index of step.dependsOn || [])visit(index);
        return result;
      };
      const timingSources=new Map(sc.steps.map(step=>{
        const sources=prerequisites(step).filter(s=>timedStep(s) && !rows.get(s.stepId).hidden);
        // Setup is a direct dependency of every step; draw it only when it determines release.
        const latest=Math.max(-Infinity,...sources.map(end));
        return [step,sources.filter(s=>!s.isLifecycle || end(s)===latest)];
      }));
      const highlight=step=>{
        const related=new Set([step.index,...prerequisites(step).map(predecessor=>predecessor.index)]);
        for(const candidate of sc.steps)rows.get(candidate.stepId).classList.toggle('dependency-related',related.has(candidate.index));
      };
      const clear=()=>{for(const row of rows.values())row.classList.remove('dependency-related');};
      for(const step of sc.steps){
        const row=rows.get(step.stepId),head=row.querySelector('.step-head'),timing=head.querySelector('.dm');
        head.querySelector('.step-offset')?.remove();
        const axis=el('button','step-gantt'),track=el('div','gantt-track');axis.type='button';axis.setAttribute('aria-expanded','false');track.setAttribute('aria-hidden','true');
        const timed=timedStep(step);
        const start=Math.max(0,step.offsetMs),duration=Math.max(0,step.durationMs);
        axis.title=timed ? '+'+fmtDur(start)+' to +'+fmtDur(start+duration)+' / '+fmtDur(duration) : step.status+' / did not run';
        axis.setAttribute('aria-label','Timing and prerequisites for '+step.displayName+': '+axis.title);
        if(timed && showTiming){
          const bar=el('span','gantt-bar');bar.setAttribute('aria-hidden','true');
          const left='min('+(100*start/scale)+'%,calc(100% - 2px))';
          bar.style.left=left;bar.style.width=(100*duration/scale)+'%';
          bar.style.maxWidth='calc(100% - '+left+')';track.appendChild(bar);
          // Released when its last prerequisite finished; any later start is queue time, hatched.
          const released=Math.max(-Infinity,...timingSources.get(step).map(end));
          if(Number.isFinite(released) && start>released){
            const wait=el('span','gantt-wait');wait.hidden=true;
            wait.dataset.label='Waited '+fmtDur(start-released);
            axis.setAttribute('aria-label',axis.getAttribute('aria-label')+'. '+wait.dataset.label+' after prerequisites finished.');
            wait.style.left=(100*Math.max(0,released)/scale)+'%';wait.style.width=(100*(start-Math.max(0,released))/scale)+'%';
            track.appendChild(wait);
          }
        }
        axis.appendChild(timing.querySelector('.step-duration'));timing.appendChild(axis);row.appendChild(track);
        const panel=el('div','step-prerequisites');panel.hidden=true;panel.id='step-prerequisites-'+(++stepDetailSequence);
        axis.setAttribute('aria-controls',panel.id);
        panel.appendChild(coverageText('span','',implicitTeardown(step) ? 'After all steps. Last to finish:' : step.dependsOn?.length ? 'After:' : 'No prerequisites'));
        for(const predecessor of prerequisites(step)){
          const index=predecessor.index;
          const bindingGuard=predecessor.isBranchBinding ? predecessor.guards?.at(-1) : null;
          const label=bindingGuard ? readableBranch(byIndex.get(bindingGuard.conditionIndex),bindingGuard.arm)+' (matched value)' : conditionTitles.get(predecessor.index) || predecessor.displayName;
          const link=coverageText('button','predecessor-link',label);link.type='button';link.dataset.from=String(index);link.dataset.to=String(step.index);
          const kinds=step.dependencies?.filter(edge=>edge.index===index).map(edge=>edge.kind) || ['dependency'];
          link.title=kinds.join(', ');
          link.addEventListener('click',()=>{
            const target=rows.get(predecessor.stepId);target.hidden=false;
            for(const branch of branches)if(branch.content.contains(target)){branch.content.hidden=false;branch.button.setAttribute('aria-expanded','true');}
            if(predecessor.isLifecycle)transitionStep(target,true);
            const control=target.querySelector('.step-gantt');control.focus({preventScroll:true});target.scrollIntoView({block:'nearest',behavior:'instant'});highlight(predecessor);
          });panel.appendChild(link);
        }
        row.appendChild(panel);
        axis.addEventListener('click',()=>{panel.hidden=!panel.hidden;axis.setAttribute('aria-expanded',String(!panel.hidden));if(panel.hidden)clear();else highlight(step);});
        axis.addEventListener('pointerenter',()=>highlight(step));axis.addEventListener('pointerleave',clear);
        axis.addEventListener('focus',()=>highlight(step));axis.addEventListener('blur',clear);
      }
      const joins=sc.steps.map(step=>({step,sources:timingSources.get(step)}))
        .filter(join=>!rows.get(join.step.stepId).hidden && join.sources.length>0 && rows.get(join.step.stepId).querySelector('.gantt-bar'));
      if(joins.length){
        const overlay=svgEl('svg',{'class':'gantt-joins','aria-hidden':'true'});
        for(const join of joins){
          join.group=svgEl('g',{'class':'gantt-join','data-join-step':join.step.stepId,'data-join-sources':JSON.stringify(join.sources.map(source=>source.stepId))});
          overlay.appendChild(join.group);
        }
        drill.appendChild(overlay);
        const drawJoins=()=>{
          // Skip collapsed cards, as drawConnections does: the observer draws when the card opens.
          if(drill.closest('.card.collapsed'))return;
          // Measure everything first, then write: interleaving reads and writes forces a layout per join.
          const origin=drill.getBoundingClientRect();
          if(!origin.width || !origin.height)return;
          const plans=joins.map(join=>{
            const row=rows.get(join.step.stepId),track=row.querySelector('.gantt-track').getBoundingClientRect();
            const sources=join.sources.map(source=>rows.get(source.stepId)).filter(source=>source.getBoundingClientRect().height>0);
            if(!track.width || !track.height || !sources.length)return {join,drawn:null};
            const start=row.querySelector('.gantt-bar').getBoundingClientRect().left-origin.left;
            const latest=Math.max(...join.sources.map(end));
            // The sync line marks the release. A visible gap before the bar is queue time.
            const release=track.left-origin.left+track.width*Math.max(0,Math.min(1,latest/scale));
            const queued=Number.isFinite(latest) && start-release>=3,x=queued ? release : start;
            const marks=[...sources,row].map(participant=>{
              // Centred on the row's timing band (the bar and sync line span it), not the heading,
              // which sits high in the band once a note adds lines below it.
              const box=participant.querySelector('.gantt-track').getBoundingClientRect();
              const source=byId.get(participant.dataset.step);
              return {source,y:(box.top+box.bottom)/2-origin.top,box,
                kind:participant===row ? 'join' : latest!==-Infinity && end(source)===latest ? 'last' : 'finished'};
            });
            return {join,drawn:{x,start,queued,track,marks}};
          });
          for(const {join,drawn} of plans){
            join.group.replaceChildren();
            const wait=rows.get(join.step.stepId).querySelector('.gantt-wait');
            if(wait)wait.hidden=!drawn?.queued;
            join.wait=wait;
            if(!drawn)continue;
            const {x:release,start,queued,track,marks}=drawn,line=svgEl('g',{'class':'gantt-join-line'});
            join.group.appendChild(line);
            const bounded=value=>Math.max(track.left-origin.left,Math.min(track.right-origin.left,value));
            for(const {source,y,box,kind} of marks){
              const segment=x=>svgEl('path',{'class':'gantt-join-segment'+(kind==='finished' ? '' : ' is-solid'),'data-source-step':source.stepId,d:'M '+x+' '+(box.top-origin.top)+' V '+(box.bottom-origin.top)});
              line.appendChild(segment(release));
              // A queued step: solid at the release, hatched while waiting, solid again where it starts.
              if(kind==='join' && queued)line.appendChild(segment(start));
              const x=kind==='join' ? start : release;
              const points=kind==='finished' ? [[x-3,y-3],[x+3,y+3],[x-3,y+3],[x+3,y-3]]
                : kind==='last' ? [[x-6,y-3],[x-2,y],[x-6,y+3]] : [[x+2,y-3],[x+6,y],[x+2,y+3]];
              const d=points.map(([px,py],index)=>(index===0 || kind==='finished' && index===2 ? 'M ' : 'L ')+bounded(px)+' '+py).join(' ');
              join.group.appendChild(svgEl('path',{'class':'gantt-join-marker','data-source-step':source.stepId,'data-kind':kind,d}));
            }
          }
        };
        const observer=new ResizeObserver(drawJoins);observer.observe(drill);(drill.openHooks ||= []).push(drawJoins);
        for(const row of rows.values()){observer.observe(row);observer.observe(row.querySelector('.gantt-track'));}
        // The observer draws on first layout; fonts can change metrics later.
        document.fonts?.ready.then(drawJoins);
        const tip=el('div','gantt-wait-tip');tip.hidden=true;tip.setAttribute('role','tooltip');drill.appendChild(tip);
        const joinByStep=new Map(joins.map(join=>[join.step.stepId,join]));
        const highlightJoin=selected=>{for(const join of joins){join.group.classList.toggle('is-hovered',join===selected);join.wait?.classList.toggle('is-hovered',join===selected);}};
        drill.addEventListener('pointermove',event=>{
          const owner=joinByStep.get(event.target.closest('.step-entry')?.dataset.step);
          const hatch=owner?.wait && !owner.wait.hidden && viewPrefs.timing ? owner.wait.getBoundingClientRect() : null;
          if(hatch && event.clientX>=hatch.left && event.clientX<hatch.right && event.clientY>=hatch.top && event.clientY<hatch.bottom){
            highlightJoin(owner);
            tip.textContent=owner.wait.dataset.label;tip.hidden=false;
            const origin=drill.getBoundingClientRect();
            tip.style.left=Math.max(0,Math.min(event.clientX-origin.left,origin.width-tip.offsetWidth))+'px';
            tip.style.top=(hatch.top-tip.offsetHeight-4>=0 ? hatch.top-tip.offsetHeight-4 : hatch.bottom+4)-origin.top+'px';
            return;
          }
          tip.hidden=true;
          let selected=null,nearest=6;
          for(const join of joins)for(const segment of join.group.querySelectorAll('.gantt-join-segment')){
            const box=segment.getBoundingClientRect(),distance=Math.abs(event.clientX-box.left);
            if(box.height && event.clientY>=box.top && event.clientY<=box.bottom && distance<nearest){selected=join;nearest=distance;}
          }
          highlightJoin(selected);
        });
        drill.addEventListener('pointerleave',()=>{tip.hidden=true;highlightJoin(null);});
      }
      drill.addEventListener('keydown',event=>{if(event.key==='Escape'){const owner=event.target.closest?.('.step-prerequisites')?.parentElement;owner?.querySelector('.step-gantt').focus({preventScroll:true});for(const row of rows.values()){row.querySelector('.step-prerequisites').hidden=true;row.querySelector('.step-gantt').setAttribute('aria-expanded','false');}clear();}});
      if(showTiming){
        // Pointing at the timing means reading the bars; pointing at a title's text or a control means
        // reading that, so the text comes back. Title cells span the row, so test the text itself.
        const onText=(node,x,y)=>{const text=document.createRange();text.selectNodeContents(node);
          return Array.from(text.getClientRects()).some(box=>x>=box.left-2 && x<=box.right+2 && y>=box.top-2 && y<=box.bottom+2);};
        drill.addEventListener('pointermove',event=>{
          const target=event.target,entry=target.closest?.('.step-entry'),title=target.closest?.('.dn');
          const reading=!entry || target.closest('button,a,.step-body,.step-notes,.step-prerequisites,.matrix-cell,.matrix-continuation,.matrix-summary-cell') || title && onText(title,event.clientX,event.clientY);
          drill.classList.toggle('gantt-focus',!reading);
        });
        drill.addEventListener('pointerleave',()=>drill.classList.remove('gantt-focus'));
      }
      return showTiming;
    }
    // every step of a scenario, in registration order, with local progressive disclosure
    function evidenceToggleHtml(kind,name,panelId,open){
      const label=kind==='logs' ? 'Logs and details' : 'Attachments';
      const glyph=kind==='logs' ? '<rect x="4" y="3" width="16" height="18" rx="2"/><path d="M8 8h8M8 12h8M8 16h5"/>' : '<path d="m21.44 11.05-9.19 9.19a6 6 0 0 1-8.49-8.49l10-10a4 4 0 0 1 5.66 5.66l-10 10a2 2 0 0 1-2.83-2.83l9.19-9.19"/>';
      return '<button type="button" class="step-evidence-toggle step-'+kind+'-toggle" data-evidence="'+kind+'" title="'+label+'" aria-label="'+esc(label+' for '+name)+'" aria-controls="'+panelId+'" aria-expanded="'+String(open)+'"><svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">'+glyph+'</svg></button>';
    }
    // Fills an empty drill in place, so a collapsed card can keep its drill and build the steps on first open.
    function fillScenarioDrill(p,sc){
      let h='<div class="step-list">';
      for(const s of sc.steps){
        let b="";
        if(s.skipReason)b+='<p class="skipnote">'+esc(s.skipReason)+'</p>';
        if(s.exception)b+='<div class="sec"><h4>Exception</h4><pre class="exc">'+esc(s.exception)+'</pre></div>';
        if(s.logMessages?.length)b+='<div class="step-logs"><ul class="logs">'+s.logMessages.map(line=>line.truncated
          ? '<li class="log-truncated">'+esc(line.text)+'</li>' : '<li>'+logMessageHtml(line,sc)+'</li>').join('')+'</ul></div>';
        if(s.traceId)b+='<details class="step-trace"><summary>Trace</summary><pre class="att-body">'+esc(s.traceId)+(s.spanId ? '\nSpan '+esc(s.spanId) : '')+'</pre></details>';
        const attachments=s.attachments?.length ? '<div class="sec">'+s.attachments.map(a=>'<details class="att"><summary><span class="an">'+esc(a.name)+'</span><span class="asz">'+attSize(a.value)+'</span></summary><pre class="att-body">'+esc(a.value)+'</pre></details>').join('')+'</div>' : '';
        const hasBody=Boolean(b || attachments),initialKind=hasBody && s.status==='failed' ? (b ? 'logs' : 'attachments') : '';
        const skipped=s.status==='skipped' || s.status==='not-taken';
        const strike=text=>skipped ? '<s>'+text+'</s>' : text;
        const status=stepStatusClass(s);
        const cls='step-entry status-'+s.status+(s.isLifecycle ? ' step-lifecycle' : '')+(hasBody ? ' has-body' : '')+(hasBody && s.status==='failed' ? ' open' : '');
        const bodyId=hasBody ? 'step-details-'+(++stepDetailSequence) : '';
        const controls=(b ? evidenceToggleHtml('logs',s.displayName,bodyId+'-logs',initialKind==='logs') : '')+
          (attachments ? evidenceToggleHtml('attachments',s.displayName,bodyId+'-attachments',initialKind==='attachments') : '');
        const panel=(kind,html)=>'<div class="step-evidence-panel" data-evidence-panel="'+kind+'" id="'+bodyId+'-'+kind+'"'+(initialKind===kind ? '' : ' hidden')+'>'+html+'</div>';
        h+='<div class="'+cls+'" data-step="'+esc(s.stepId)+'"'+(initialKind ? ' data-evidence-kind="'+initialKind+'"' : '')+'><div class="step-head">'+
          '<span class="stw" aria-hidden="true"></span>'+
          '<span class="scenario-status '+status+'" role="img" aria-label="'+esc(s.status)+'"></span>'+
          '<span class="dn">'+strike(stepTitleHtml(s,sc))+'</span><span class="dm">'+(controls ? '<span class="step-evidence">'+controls+'</span>' : '')+(Number.isFinite(s.offsetMs) ? '<span class="step-offset" title="Time from scenario start">+'+fmtDur(s.offsetMs)+'</span>' : '')+'<span class="step-duration" title="Step duration">'+fmtDur(s.durationMs)+'</span></span>'+stepNotesHtml(s.notes,s.noteMessages,sc)+'</div>'+
          (hasBody ? '<div class="step-body" id="'+bodyId+'"'+(initialKind ? '' : ' inert')+'>'+(b ? panel('logs',b) : '')+(attachments ? panel('attachments',attachments) : '')+'</div>' : '')+'</div>';
      }
      p.innerHTML=h+'</div>';bindResourceMessages(p,sc);
      p.addEventListener('click',event=>{
        const control=event.target.closest?.('button[data-evidence]');if(!control)return;
        const entry=control.closest('.step-entry'),kind=control.dataset.evidence;
        transitionStep(entry,!entry.classList.contains('open') || entry.dataset.evidenceKind!==kind,kind);
      });
      return p;
    }
