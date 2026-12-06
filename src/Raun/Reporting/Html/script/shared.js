// What every part of the report uses: escaping, elements, formatting, colours, the viewer's layout choices.

const esc = (x) => String(x == null ? "" : x).replaceAll("&", "&amp;").replaceAll("<", "&lt;")
  .replaceAll(">", "&gt;").replaceAll('"', "&quot;").replaceAll("'", "&#39;");
const el = (tag, cls) => { const e = document.createElement(tag); if (cls) e.className = cls; return e; };

// milliseconds to one decimal: the timings are measured, not exact, and more digits are noise
function fmtMs(ms){ return Number(ms).toFixed(1) + " ms"; }

function fmtDur(ms){
  if (ms >= 1000) return (ms / 1000).toFixed(2) + " s";
  return fmtMs(ms);
}
// ---- resource colours: the eight categorical slots (--cat-1..8, stepped per theme in CSS) ----
// Type and key labels use separate categorical slots; matrix identities get their own palette.
const CAT_SLOTS = 8;
const KEY_SLOTS = 7; // keys hash into slots 1..7 only
const catVar = (i) => "var(--cat-" + ((i % CAT_SLOTS) + 1) + ")";
const typeSlotMap = new Map();
const hashOf = (k) => { let h = 0; for (let i = 0; i < (k || "").length; i++) h = (h * 31 + k.charCodeAt(i)) >>> 0; return h; };

function typeSlot(t){
  if (!typeSlotMap.has(t)) typeSlotMap.set(t, typeSlotMap.size);
  return typeSlotMap.get(t) % CAT_SLOTS;
}

function typeColor(t){ return catVar(typeSlot(t)); }
// Viewer layout choices (timing shown, resource lanes collapsed), shared by every scenario and
// remembered in this browser. Storage can be missing or blocked: the defaults still render.
const VIEW_PREFS_KEY="raun.report.view";
const viewPrefs={timing:true,lanesCollapsed:false};

function setViewPrefs(next){
  Object.assign(viewPrefs,next);
  try{localStorage.setItem(VIEW_PREFS_KEY,JSON.stringify(viewPrefs));}catch{}
  document.documentElement.classList.toggle("timing-off",!viewPrefs.timing);
  document.dispatchEvent(new Event("raun-view"));
}

// Listen for view changes while the node is on the page; a re-rendered report drops the old one.
function onViewChange(node,update){
  const listener=()=>{if(node.isConnected)update();else document.removeEventListener("raun-view",listener);};
  document.addEventListener("raun-view",listener);
}
// "Ns.Class.Method" -> "Method": the row shows the short name, the expanded card the full one
const shortName = (cls) => !cls ? "" : cls.slice(cls.lastIndexOf(".") + 1);

function coverageText(tag, cls, text){
  const node = el(tag, cls);
  node.textContent = text;
  return node;
}

function hiddenFlowStep(step){
  return Boolean((step.isBranchBinding || step.isValueMerge || step.isGroupArray) && step.status!=="failed");
}

function stepStatusClass(step){
  return ["passed","failed","not-taken"].includes(step.status)?step.status:"skipped";
}

function reportIdentifierHtml(value,fullName,className,sourceUrl){
  if(!value)return "";
  let address=null;
  try{const parsed=new URL(sourceUrl);if(['https:','http:'].includes(parsed.protocol))address=parsed.href;}catch{}
  const tag=address ? 'a' : 'span';
  return '<span class="report-meta"><'+tag+' class="leading-ellipsis '+className+'" title="'+esc(fullName)+'"'+
    (address ? ' href="'+esc(address)+'" target="_blank" rel="noopener noreferrer"' : '')+'><span dir="ltr">'+esc(value)+'</span></'+tag+'></span>';
}

// small helper: create a namespaced SVG element with a set of attributes
function svgEl(tag, attrs){
  const e = document.createElementNS("http://www.w3.org/2000/svg", tag);
  if (attrs) for (const k in attrs) e.setAttribute(k, attrs[k]);
  return e;
}

// keyColor(type, key) -> a stable categorical slot per identifier, never the type's own slot and
// never slot 8 (red reads as failure on a plain identifier); KEY_SLOTS lives beside CAT_SLOTS
function keyColor(type, key){
  const ts = typeSlot(type);
  let slot = hashOf(key) % KEY_SLOTS;
  if (slot === ts) slot = (slot + 1) % KEY_SLOTS;
  return catVar(slot);
}
