import {el,button,when,meter,windowName,showError} from './live.js';
const $ = id=>document.getElementById(id);
const send = message=>chrome.webview.postMessage(message);
const tray = location.search === '?tray';
const main = document.querySelector('main');
const dialog = document.querySelector('dialog');
let s, confirming, timer;
const system = matchMedia('(prefers-color-scheme: dark)');
function frame() {
  const dark = s?.theme === 'dark' || (s?.theme === 'system' && system.matches);
  document.documentElement.classList.toggle('dark', dark);
  document.documentElement.style.colorScheme = dark ? 'dark' : 'light';
  send(dark ? 'darkFrame' : 'lightFrame');
}
system.onchange = frame;
function action(label,cmd,cls='quiet',disabled=false) {
  const result = button(label,cls,()=>{ dialog.close(); send(cmd); },cmd);
  result.disabled = disabled;
  return result;
}
const waiting = ()=>s.signIn.state==='waiting';
const setup = ()=>s.step!=='accounts';
const isEmpty = a=>a.skippedUntil>Date.now() || a.usage?.status==='exhausted';
const emailOf = name=>s.accounts.find(a=>a.name===name)?.email ?? name;
const bar = w=>meter({minutes:w.minutes,usedPercent:100-w.left,resetsAt:w.resetsAt});

function rowActions(a) {
  if (a.inUse) return null;
  const wrap = (...buttons)=>el('div',{className:'actions'},...buttons);
  if (confirming===a.name) {
    return wrap(button('Keep','text',()=>{ confirming=null; render(); },'keep'),
      action('Disconnect','remove:'+a.name,'text danger',s.busy));
  }
  const ask = button('Disconnect…','text',()=>{ confirming=a.name; render(); document.querySelector('[data-focus="keep"]')?.focus(); },'ask-'+a.name);
  ask.disabled = s.busy;
  return wrap(ask,action('Use this one','switch:'+a.name,'quiet',s.busy));
}

function accountRow(a) {
  const until = Math.max(a.skippedUntil,a.usage?.resetsAt ?? 0);
  const row = el('li',{className:'account'},
    el('div',{className:'who'},el('span',{className:'email',textContent:a.email,title:a.email}),
      el('span',{className:'plan',textContent:a.plan}),
      a.inUse && el('span',{className:'badge good',textContent:'In use'}),
      isEmpty(a) && el('span',{className:'badge bad',textContent:until>Date.now() ? 'At limit until '+when(until) : 'At limit'}),
      rowActions(a)));
  if (!a.usage) row.append(el('p',{className:'problem',textContent:'Checking usage…'}));
  else if (a.usage.status==='unknown') row.append(el('p',{className:'problem',
    textContent:'Usage could not be read. If this stays, connect this account again.'}));
  else row.append(el('div',{className:'meters'},...a.usage.windows.map(bar)));
  return row;
}
function summary() {
  const {accounts}=s;
  if (setup()) return 'Set up Codex to manage your accounts.';
  if (!accounts.length) return 'Connect your first account to begin.';
  if (accounts.length===1) return 'Connect at least one more account so Codex has somewhere to switch.';
  const ready = accounts.filter(a=>!isEmpty(a)).length;
  return ready ? ready+' of '+accounts.length+' accounts have usage left.' : 'Every account is at its limit.';
}

function signInPanel() {
  const cancel = action('Cancel','cancel');
  const {email,isNew,copyAvailable} = s.signIn;
  const views = {
    detecting:['Checking Codex…','Looking for your installation.'],
    missing:['Install Codex','Install a private copy of Codex '+s.version+' without changing your current setup.',
      action('Check again','detect','text'),action('Install Codex','install')],
    unavailable:['Setup paused',s.message,action('Try again','detect')],
    installing:['Installing Codex…','Downloading and verifying the official Windows tools.',cancel],
    waiting:['Finish in your browser',copyAvailable ? 'To use a different account, copy the link and open it in any other browser.' : 'Opening the sign-in page…',
      copyAvailable && action('Copy link','copy'),cancel],
    failed:['Sign-in did not work',s.message || 'The sign-in was not completed.',action('Close','cancel','text'),action('Try again','connect')],
    connected:[isNew ? email+' is connected' : email+' was already connected',
      isNew ? 'Add the next one, or you are done.' : 'Its sign-in was refreshed. Sign in with a different account to add another.',
      action('Done','cancel','text'),action('Connect another','connect')],
  };
  const view=views[setup() ? s.step : s.signIn.state];
  $('signin').hidden=!view;
  if (!view) return $('signin').replaceChildren();
  const [title,text,...buttons]=view;
  $('signin').replaceChildren(el('div',{},el('strong',{textContent:title}),el('p',{textContent:text})),el('div',{},...buttons));
}
function desktopPanel() {
  $('desktop').hidden=!s.staleDesktop || setup();
  $('desktop').replaceChildren(...($('desktop').hidden ? [] : [
    el('div',{},el('strong',{textContent:'ChatGPT is still using '+s.staleDesktop}),
      el('p',{textContent:'Restart it to use your current account. Your chats are kept, but unsent text may be lost.'})),
    el('div',{},action('Restart ChatGPT','restartDesktop','quiet',s.busy))]));
}
function historyRow({at,type,from,to,until}) {
  const text = {
    limit:()=>emailOf(from)+' hit its limit. Switched to '+emailOf(to)+'.',
    manual:()=>'You switched to '+emailOf(to)+'.',
    waiting:()=>'Every account was at its limit. Waiting until '+when(until)+'.',
  }[type]();
  return el('li',{},el('span',{textContent:text}),el('time',{textContent:when(at)}));
}
function renderTray() {
  const active=s.accounts.find(a=>a.inUse);
  const others=s.accounts.filter(a=>!a.inUse);
  const first=active?.usage?.windows[0];
  const items=others.map(a=>action('Switch to '+a.email,'switch:'+a.name,'quiet',s.busy));
  main.replaceChildren(el('div',{className:'group tray-info'},
    el('strong',{textContent:active?.email || 'Finish setup in Switchover'}),
    active && el('p',{className:'problem',textContent:isEmpty(active) ? 'Limit reached'
      : first ? windowName(first.minutes)+' · '+first.left+'% left' : 'Usage unavailable'}),
    first && bar(first)),
    ...items,action('Open Switchover','open','text'),action('Quit Switchover','quit','text'));
  main.querySelector('button:enabled')?.focus({preventScroll:true});
}
function render() {
  if (tray) return renderTray();
  const focus=document.activeElement?.dataset.focus;
  $('summary').textContent=summary();
  $('accounts').hidden=!s.accounts.length;
  $('accounts').replaceChildren(...s.accounts.map(accountRow));
  signInPanel();
  desktopPanel();
  $('connect').disabled=s.busy || setup();
  $('checked').textContent=setup() || !s.accounts.length ? '' : s.checking || !s.checkedAt ? 'Checking usage…' : 'Usage checked at '+when(s.checkedAt)+'.';
  $('refresh').hidden=setup() || !s.accounts.length || s.checking || !s.checkedAt || s.busy;
  $('switching').checked=s.switching;
  $('switching').disabled=s.busy || setup();
  $('switching-text').textContent=s.switching ? 'Codex moves to the next account when one hits its limit.'
    : 'Off. Codex stops when the current account hits its limit.';
  $('history').replaceChildren(...(s.history.length ? s.history.map(historyRow)
    : [el('li',{className:'empty',textContent:'Nothing yet. Every automatic and manual switch will be listed here.'})]));
  renderUpdate();
  if (focus) document.querySelector('[data-focus="'+CSS.escape(focus)+'"]')?.focus({preventScroll:true});
}
function renderUpdate() {
  const panel=$('update');
  $('settings').textContent=['available','ready'].includes(s.update.step) ? 'Update available' : 'Settings';
  $('settings').setAttribute('aria-label',$('settings').textContent==='Settings' ? 'Settings' : 'Settings, update available');
  if (!panel) return;
  const check=['Check for updates','updateCheck'];
  const views={
    idle:['',...check],
    checking:['Checking for updates…'],
    current:['You have the latest version.',...check],
    available:['Version '+s.update.next+' is available.','Update','updateInstall'],
    downloading:['Downloading version '+s.update.next+'… This can take a few minutes.'],
    ready:['Version '+s.update.next+' is ready. Switchover will close and reopen.','Restart to update','updateInstall'],
    offline:['Couldn’t reach GitHub. Check your connection.',...check],
    limited:['GitHub is limiting requests. Try again in an hour.',...check],
    space:['Free up some disk space, then check again.',...check],
    failed:['The update didn’t work. Your current version is unchanged.',...check],
    standalone:['Updates need the installed app.'],
  };
  const [text,label,command]=views[s.update.step];
  const control=label && button(label,'quiet',()=>send(command),'update');
  if (control) control.disabled=command==='updateInstall' && s.busy;
  panel.replaceChildren(el('div',{},el('strong',{textContent:'Version '+s.update.version}),
    el('p',{className:'problem',textContent:text})),...(control ? [control] : []));
}
$('switching').onchange=event=>send('switching:'+(event.target.checked ? 'on' : 'off'));
function settings() {
  if (!s) return;
  const themes = ['system','light','dark'].map(k=>action(k[0].toUpperCase()+k.slice(1),'theme:'+k,k===s.theme ? 'quiet' : 'text',s.busy));
  dialog.replaceChildren(el('div',{className:'heading'},el('h2',{id:'title',textContent:'Settings'}),
    button('Close','text',()=>dialog.close(),'close')),
    el('div',{className:'themes'},...themes),
    el('p',{className:'problem',textContent:'Keep Switchover open or in the tray so it can move the ChatGPT app too. After installing, reopen your terminals once so the codex command switches by itself. OpenAI’s terms do not allow rotating accounts to get around limits, and accounts can be suspended for it.'}),
    action('Open tray menu  ·  Ctrl+T','tray','text'),
    action('Quit Switchover','quit','text'),
    el('div',{id:'update',role:'status'}));
  renderUpdate();
  dialog.showModal();
}
$('settings').onclick=settings;
$('min').onclick=()=>send('minimize');
$('hide').onclick=()=>send('hide');
$('connect').onclick=()=>send('connect');
$('refresh').onclick=()=>send('refresh');
dialog.onclick=e=>{ if(e.target===dialog) dialog.close(); };
document.addEventListener('keydown',event=>{
  if (event.ctrlKey && event.key.toLowerCase()==='t') {
    event.preventDefault(); dialog.close(); send(tray ? 'dismiss' : 'tray');
  }
  if (s && event.key==='Escape' && !dialog.open) {
    if (tray) send('dismiss');
    else if (waiting()) send('cancel');
    else { confirming=null; render(); }
  }
});
chrome.webview.addEventListener('message',({data})=>{
  s=data;
  if (!s.accounts.some(a=>a.name===confirming && !a.inUse)) confirming=null;
  frame();
  render();
  if (tray) return;
  const message=s.step==='unavailable' || s.signIn.state==='failed' ? '' : s.message;
  const error=/couldn|could not|didn’t|failed|busy|no longer|before removing/i.test(message);
  showError(error ? message : '');
  clearTimeout(timer);
  $('notice').textContent=error ? '' : message;
  timer=setTimeout(()=>$('notice').textContent='',4000);
});
document.body.className=tray ? 'tray' : '';
send('ready');
