    // keyColor(type, key) -> a stable categorical slot per identifier, never the type's own slot and
    // never slot 8 (red reads as failure on a plain identifier); KEY_SLOTS lives beside CAT_SLOTS
    function keyColor(type, key){
      const ts = typeSlot(type);
      let slot = hashOf(key) % KEY_SLOTS;
      if (slot === ts) slot = (slot + 1) % KEY_SLOTS;
      return catVar(slot);
    }

    // resChip(type, key) -> clickable "Type:key" text, type in the type colour and key in the key colour;
    // data-res is the identity every chip for the same resource shares, which the click handler matches on.
    function resChip(type, key){
      const c = typeColor(type);
      return '<button type="button" class="res-chip" data-res="' + esc(type + ":" + key) + '"' +
        ' style="--rc:' + c + '" title="highlight every step touching ' + esc(type) + ":" + esc(key) + '">' +
        '<span class="rt" style="--c:' + c + '">' + esc(type) + '</span>:<span class="rk" style="--c:' + keyColor(type, key) + '">' + esc(key) + "</span></button>";
    }

    // logHtml(line) -> a "[resource] {Verb} {Type}: {key}" log line with the identity as a chip; any other line escaped as-is
    function logHtml(line){
      const m = RESOURCE_LINE.exec(line);
      if (!m) return esc(line);
      return esc(m[1] || "") + '<span class="lg-tag">[resource]</span> ' + esc(m[2]) + " " + resChip(m[3], m[4]);
    }

    // Plain canonical entries retain the established lifecycle-log compatibility path.
    // Only the existing [resource] grammar is parsed, never arbitrary mention prose or modern IDs.
    function logMessageHtml(message,sc){
      return message.parts && message.parts.some(part=>part.resourceId)
        ? messageHtml(message,sc) : logHtml(message.text);
    }

    function messageHtml(message,sc){
      if (!message || !message.parts) return esc(message && message.text);
      return message.parts.map(part=>{
        const resource=part.resourceId && (sc.resources || []).find(r=>r.id===part.resourceId);
        if (!resource) return esc(part.text);
        const identity=(resource.qualifiedType || resource.type) + ": " + resource.key;
        return '<span class="resource-mention"><button type="button" class="message-resource" data-message-resource="' +
          esc(resource.id) + '"' + (part.data!=null ? ' data-resource-data="'+esc(part.data)+'" data-resource-truncated="'+String(Boolean(part.dataTruncated))+'"' : '') + ' aria-label="Highlight ' + esc(identity) + '" aria-pressed="false">' + esc(part.text) + '</button>' +
          '</span>';
      }).join("");
    }
    function closeResourceHover(){
      const active=bindResourceHover.active;if(!active)return;
      clearTimeout(active.timer);active.card.remove();active.chip.removeAttribute("aria-describedby");
      bindResourceHover.active=null;
    }
    async function copyResourceText(value){
      try{if(typeof navigator!=="undefined" && navigator.clipboard?.writeText){await navigator.clipboard.writeText(value);return;}}catch{}
      const input=el("textarea");input.value=value;input.style.position="fixed";input.style.left="-9999px";
      document.body.appendChild(input);
      try{input.select();if(!document.execCommand?.("copy"))throw new Error("Clipboard unavailable");}finally{input.remove();}
    }
    function formatResourceSnapshot(value,keepTrackingIds=false){
      if(value===null)return null;
      try{JSON.parse(value);}catch{return value;}
      // Remove unused serializer tracking IDs from the view, keeping exact numeric tokens and raw copying.
      // Shared/cyclic graphs retain their IDs so $ref still has an identifiable target.
      const tokens=value.match(/"(?:\\.|[^"\\])*"|[^\s]/g) || [];
      const isKey=(token,index,name)=>token[0]==='"' && tokens[index+1]===":" && JSON.parse(token)===name;
      if(!keepTrackingIds && !tokens.some((token,index)=>isKey(token,index,"$ref"))){
        const visible=[];
        for(let index=0;index<tokens.length;index++){
          if(isKey(tokens[index],index,"$id") && tokens[index+2]?.[0]==='"'){
            if(visible.at(-1)===","){visible.pop();index+=2;}
            else index+=tokens[index+3]==="," ? 3 : 2;
          }else visible.push(tokens[index]);
        }
        value=visible.join("");
      }
      let output="",depth=0,quoted=false,escaped=false,previous="";
      const indent=()=>"  ".repeat(depth);
      for(let index=0;index<value.length;index++){
        const character=value[index];
        if(quoted){
          output+=character;
          if(escaped)escaped=false;else if(character==="\\")escaped=true;else if(character==='"'){quoted=false;previous='"';}
          continue;
        }
        if(/\s/.test(character))continue;
        if(character==='"'){quoted=true;output+=character;}
        else if(character==="{" || character==="["){
          output+=character;depth++;
          let next=index+1;while(next<value.length && /\s/.test(value[next]))next++;
          if(value[next]!=="}" && value[next]!=="]")output+="\n"+indent();
        }else if(character==="}" || character==="]"){
          depth--;if(previous!=="{" && previous!=="[")output+="\n"+indent();output+=character;
        }else if(character===",")output+=",\n"+indent();
        else if(character===":")output+=": ";
        else output+=character;
        previous=character;
      }
      return output;
    }
    function resourceSnapshotHtml(value){
      try{JSON.parse(value);}catch{return esc(value);}
      // Parse token boundaries, not numeric values: copying must never round captured numbers.
      const tokens=value.match(/"(?:\\.|[^"\\])*"|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|true|false|null|[{}\[\]:,]/g);
      let index=0;
      const read=()=>{
        const start=index,token=tokens[index++],items=[];
        if(token==="{" || token==="["){
          while(tokens[index]!=="}" && tokens[index]!=="]"){
            const key=token==="{" ? tokens[index++] : null;
            if(key!==null)index++;
            items.push({key,value:read()});
            if(tokens[index]===",")index++;
          }
          index++;
        }
        return {token,items,raw:tokens.slice(start,index).join("")};
      };
      const root=read(),hideIds=!tokens.some((token,i)=>token[0]==='"' && tokens[i+1]===":" && JSON.parse(token)==="$ref");
      const button=(text,value,kind,label)=>'<button type="button" class="resource-json-token resource-json-'+kind+'" data-resource-copy="token" data-copy-text="'+esc(value)+'" title="'+esc(label)+'" aria-label="'+esc(label)+'">'+esc(text)+'</button>';
      const render=(node,depth)=>{
        const composite=node.token==="{" || node.token==="[";
        const kind=composite ? "punctuation" : node.token[0]==='"' ? "string" : node.token==="null" ? "null" : /^(true|false)$/.test(node.token) ? "boolean" : "number";
        const copy=composite ? formatResourceSnapshot(node.raw,true) : kind==="string" ? JSON.parse(node.token) : node.token;
        const opening=button(node.token,copy,kind,composite ? "Copy "+(node.token==="{" ? "object" : "array")+" value" : "Copy value: "+copy);
        if(!composite)return opening;
        const items=node.items.filter(item=>!(hideIds && item.key!==null && JSON.parse(item.key)==="$id" && item.value.token[0]==='"'));
        const closing=node.token==="{" ? "}" : "]";
        if(!items.length)return opening+closing;
        return opening+"\n"+items.map(item=>"  ".repeat(depth+1)+(item.key===null ? "" : button(item.key,JSON.parse(item.key),"key","Copy property name: "+JSON.parse(item.key))+": ")+render(item.value,depth+1)).join(",\n")+"\n"+"  ".repeat(depth)+closing;
      };
      return render(root,0);
    }
    function bindResourceHover(root,sc){
      const show=ev=>{
        if(bindResourceHover.active && ev.target.closest?.(".resource-hover")===bindResourceHover.active.card){clearTimeout(bindResourceHover.active.timer);return;}
        const chip=ev.target.closest && ev.target.closest("[data-message-resource],.res-chip");if(!chip)return;
        const matches=(sc.resources || []).filter(r=>chip.dataset.messageResource!==undefined ? r.id===chip.dataset.messageResource : r.type+":"+r.key===chip.dataset.res);
        if(matches.length!==1)return;
        const active=bindResourceHover.active;
        if(active?.chip===chip){clearTimeout(active.timer);return;}
        closeResourceHover();
        const resource=matches[0],captured=chip.getAttribute("data-resource-data");
        const truncated=chip.getAttribute("data-resource-truncated")==="true";
        const display=captured===null ? null : resourceSnapshotHtml(captured);
        const card=el("span","resource-hover"),id="resource-hover-"+(++messageInspectorSequence);
        card.id=id;card.setAttribute("role","dialog");card.setAttribute("aria-label","Resource details");card.setAttribute("popover","manual");
        card.innerHTML='<span class="resource-hover-title" title="'+esc(resource.type+' · '+resource.key)+'"><span class="resource-hover-type">'+esc(resource.type)+'</span><span class="report-meta-dot"> · </span><span class="resource-hover-id">'+esc(resource.key)+'</span></span>'+
          (chip.dataset.resourceEvent ? '<span class="resource-hover-event">'+esc(chip.dataset.resourceEvent)+'</span>' : '')+
          (captured===null ? '<span class="resource-hover-empty">No captured data</span>' : '<pre>'+display+'</pre>')+
          (truncated ? '<span class="resource-hover-truncated">Captured data is truncated</span>' : '')+
          '<span class="resource-hover-actions"><span class="resource-copy-status" role="status" aria-live="polite"></span>'+
          '<button type="button" data-resource-copy="id" title="Copy the resource key">Copy ID</button>'+
          '<button type="button" data-resource-copy="label" title="Copy the readable label">Copy label</button>'+
          '<button type="button" data-resource-copy="data" title="Copy the captured object">Copy JSON</button></span>';
        const copyId=card.querySelector('[data-resource-copy="id"]'),copyLabel=card.querySelector('[data-resource-copy="label"]'),copyData=card.querySelector('[data-resource-copy="data"]');
        copyData.disabled=captured===null;copyLabel.disabled=!resource.label;
        for(const button of card.querySelectorAll('[data-resource-copy]'))button.addEventListener("click",async event=>{
          event.stopPropagation();
          const value=button===copyId ? String(resource.key) : button===copyLabel ? resource.label : button===copyData ? formatResourceSnapshot(captured,true) : button.getAttribute("data-copy-text");
          if(value===null)return;
          clearTimeout(button.copyFeedbackTimer);
          if(button.copyFeedbackTitle===undefined)button.copyFeedbackTitle=button.getAttribute("title");
          const title=button.copyFeedbackTitle,status=card.querySelector(".resource-copy-status");
          try{await copyResourceText(value);button.setAttribute("data-copy-state","copied");button.setAttribute("title","Copied");status.textContent="Copied";}
          catch{button.setAttribute("data-copy-state","failed");button.setAttribute("title","Copy failed");status.textContent="Copy failed";}
          button.copyFeedbackTimer=setTimeout(()=>{button.removeAttribute("data-copy-state");if(title===null)button.removeAttribute("title");else button.setAttribute("title",title);status.textContent="";},1600);
        });
        card.addEventListener("click",event=>event.stopPropagation());
        chip.parentElement.appendChild(card);card.showPopover();chip.setAttribute("aria-describedby",id);
        bindResourceHover.active={chip,card,timer:null};
        const rect=chip.getBoundingClientRect?.() || {left:12,top:12,bottom:32},width=card.offsetWidth || 400,height=card.offsetHeight || 240;
        card.style.left=Math.max(12,Math.min(rect.left,(window.innerWidth || 1024)-width-12))+"px";
        const below=rect.bottom+6;
        card.style.top=Math.max(12,below+height>(window.innerHeight || 768)-12 ? rect.top-height-6 : below)+"px";
      };
      const leave=ev=>{
        const active=bindResourceHover.active;if(!active)return;
        const next=ev.relatedTarget;
        if(next && (next===active.chip || next.closest?.(".resource-hover")===active.card))return;
        clearTimeout(active.timer);active.timer=setTimeout(closeResourceHover,80);
      };
      root.addEventListener("mouseover",show);root.addEventListener("focusin",show);
      root.addEventListener("mouseout",leave);root.addEventListener("focusout",leave);
    }
    function bindResourceMessages(root,sc){
      if(root.dataset.resourceBound)return;
      root.dataset.resourceBound="true";bindResourceHover(root,sc);
      const clear=()=>{
        const active=bindResourceMessages.active;
        if(!active)return;
        for(const node of active.root.querySelectorAll(".message-resource,.res-chip")){
          node.classList.remove("hl");node.setAttribute("aria-pressed","false");
        }
        for(const node of active.root.querySelectorAll(".step-entry,.resource-activity-hit")){
          node.classList.remove("res-hit");node.classList.remove("resource-activity-hit");
        }
        bindResourceMessages.active=null;
      };
      if(!bindResourceMessages.listening){
        document.addEventListener("click",()=>{clear();closeResourceHover();});
        document.addEventListener("keydown",ev=>{if(ev.key==="Escape"){clear();closeResourceHover();}});
        bindResourceMessages.listening=true;
      }
      root.addEventListener("click",ev=>{
        const chip=ev.target.closest && ev.target.closest("[data-message-resource],.res-chip");
        if(!chip)return;
        ev.stopPropagation();
        const modern=chip.dataset.messageResource!==undefined;
        const id=modern ? chip.dataset.messageResource : chip.dataset.res;
        const previous=bindResourceMessages.active;
        const same=previous && previous.root===root && previous.id===id && previous.modern===modern;
        clear();if(same)return;
        bindResourceMessages.active={root,id,modern};
        const resource=modern ? (sc.resources || []).find(r=>r.id===id) : null;
        const related=new Set((resource?.events || []).map(event=>event.stepId));
        for(const node of root.querySelectorAll(".message-resource,.res-chip")){
          const match=modern ? node.dataset.messageResource===id : node.dataset.messageResource===undefined && node.dataset.res===id;
          if(!match)continue;
          node.classList.add("hl");node.setAttribute("aria-pressed","true");
          const entry=node.closest(".step-entry");if(entry)entry.classList.add("res-hit");
        }
        for(const activity of root.querySelectorAll("[data-resource-activity]")){
          if(!modern || activity.dataset.resourceActivity!==id)continue;
          activity.classList.add("resource-activity-hit");
          const entry=activity.closest(".step-entry");if(entry)entry.classList.add("res-hit");
        }
        for(const entry of root.querySelectorAll(".step-entry"))if(related.has(entry.dataset.step))entry.classList.add("res-hit");
      });
      root.addEventListener("keydown",ev=>{
        if(ev.key==="Escape"){clear();closeResourceHover();}
        if(ev.target.closest && ev.target.closest("[data-message-resource],.res-chip"))ev.stopPropagation();
      });
    }

