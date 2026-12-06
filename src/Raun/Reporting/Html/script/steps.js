// A scenario's step list: titles, branch names, logs and attachments.

let stepDetailSequence = 0;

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
