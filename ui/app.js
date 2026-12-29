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
const pending = ()=>s.target >= 0;
const known = a=>a && !a.disconnected && !a.unavailable && a.primary;
const blocked = a=>a?.blocked || s.workspace || s.exhausted;
const unavailable = a=>s.busy || !s.finished || pending() || !known(a) || blocked(a) || blocked(s.accounts[0]);

function rowActions(a,index) {
  const busy = s.busy || pending() || !s.finished;
  const wrap = (...buttons)=>el('div',{className:'actions'},...buttons);
  if (confirming === a.id) {
    return wrap(button('Keep','text',()=>{ confirming=null; render(); },'keep'),
      action('Disconnect','remove:'+a.id,'text danger',busy));
  }
  const controls = [];
  if (index > 0 || s.accounts.length === 1) {
    const ask = button('Disconnect…','text',()=>{ confirming=a.id; render(); document.querySelector('[data-focus="keep"]')?.focus(); },'ask-'+a.id);
    ask.disabled = !!busy;
    controls.push(ask);
  }
  if (!known(a))
    controls.push(action('Reconnect','reconnect:'+a.id,'quiet',busy));
  else if (index > 0) controls.push(action('Use this one','switch:'+a.id,'quiet',unavailable(a)));
  else if (s.finished) {
    const reconnect = action('Reconnect','reconnect:'+a.id,'text reconnect',busy);
    reconnect.title = 'Sign in to this profile again';
    controls.push(reconnect);
  }
  return controls.length ? wrap(...controls) : null;
}

function accountRow(a,index) {
  const full = [a.primary,a.secondary].find(w=>w?.Left===0);
  const until = full?.Reset*1000;
  const row = el('li',{className:'account'},
    el('div',{className:'who'},el('span',{className:'email',textContent:a.name,title:a.name}),
      el('span',{className:'plan',textContent:a.plan || ''}),
      index===0 && el('span',{className:'badge good',textContent:'In use'}),
      blocked(a) && el('span',{className:'badge bad',textContent:s.workspace ? 'Workspace limit' :
        until>Date.now() ? 'At limit until '+when(until) : 'At limit'}),
      rowActions(a,index)));
  if (!known(a)) {
    row.append(el('p',{className:'problem',textContent:a.disconnected ? 'Your sign-in expired. Reconnect this account.' :
      'Usage could not be read. Check your connection and try again.'}));
  } else {
    row.append(el('div',{className:'meters'},...[a.primary,a.secondary].filter(Boolean).map(w=>meter({
      minutes:w.Minutes,usedPercent:100-w.Left,resetsAt:w.Reset*1000
    }))));
  }
  return row;
}
function summary() {
  const accounts=s.accounts;
  if (['detecting','unavailable','missing','installing'].includes(s.step)) return 'Set up Codex to manage your accounts.';
  if (s.workspace) return 'Workspace limit reached. Wait for the reset or contact your administrator.';
  if (!accounts.length) return 'Connect your first account to begin.';
  if (accounts.length===1) return 'Connect one more account to switch between them.';
  const ready = accounts.filter(a=>known(a) && !blocked(a)).length;
  if (ready) return ready+' of '+accounts.length+' accounts have usage left.';
  return accounts.every(blocked) ? 'Every account is at its limit.' : 'Usage unavailable. Check again later.';
}

function signInPanel() {
  const link = action('Copy link','copy','quiet',!s.copyAvailable);
  const cancel = action('Cancel','cancel');
  const views = {
    detecting:['Checking Codex…','Looking for a verified installation.'],
    missing:[s.otherBuild ? 'A different Codex build was found' : 'Install Codex',
      (s.otherBuild ? 'Switchover couldn’t verify that build. ' : '')+
      'Install a private copy of Codex '+s.version+' without changing your current setup.',
      action('Check again','detect','text'),action('Install Codex','install')],
    unavailable:['Setup paused',s.message,action('Try again','detect')],
    installing:['Installing Codex…','Downloading and verifying the official Windows tools.',cancel],
    starting:['Opening the sign-in page…','Please wait.',cancel],
    waiting:['Finish in your browser','To use a different account, copy the link and open it in any other browser.',link,cancel],
    failed:['Sign-in did not work',s.message,action('Close','cancel','text'),action('Try again','retry')],
    done:[s.accounts[1]?.name+' is connected','Both accounts are ready.',action('Done','finish')],
  };
  if (s.step==='connect' && s.accounts.length) views.connect=[s.accounts[0].name+' is connected','Add the next one, or you are done.',
    action('Done','finish','text'),action('Connect another','connect')];
  const view=views[s.step];
  $('signin').hidden=!view;
  if (!view) return $('signin').replaceChildren();
  const [title,text,...buttons]=view;
  $('signin').replaceChildren(el('div',{},el('strong',{textContent:title}),el('p',{textContent:text})),el('div',{},...buttons));
}
function renderTray() {
  const [a,...others]=s.accounts;
  const status=known(a) ? windowName(a.primary.Minutes)+' · '+a.primary.Left+'% left' : 'Usage unavailable';
  const items=others.map(x=>action('Switch to '+x.name,'switch:'+x.id,'quiet',unavailable(x)));
  main.replaceChildren(el('div',{className:'group tray-info'},
    el('strong',{textContent:a?.name || 'Finish setup in Switchover'}),
    a && el('p',{className:'problem',textContent:blocked(a) ? 'Limit reached' : status}),
    known(a) && meter({minutes:a.primary.Minutes,usedPercent:100-a.primary.Left,resetsAt:a.primary.Reset*1000})),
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
  $('connect').disabled=!!s.busy || !['connect','accounts'].includes(s.step);
  $('checked').textContent=s.busy ? '' : s.checkedAt && s.accounts.length ? 'Usage checked at '+when(s.checkedAt)+'.' : '';
  $('refresh').hidden=s.busy || !s.finished || pending();
  $('switching').checked=s.automatic;
  $('switching').disabled=s.busy || !s.finished || s.step!=='accounts';
  const destination=s.accounts[s.backup]?.name || 'your backup';
  $('switching-text').textContent=s.busy ? 'Please wait for the current check to finish.'
    : !s.finished ? 'Finish account setup to choose a backup.'
    : s.step!=='accounts' ? 'Finish the current step to change this setting.'
    : s.automatic
    ? (s.paused ? 'Paused until Codex confirms both accounts have available usage. ' : 'On. ') +
      'After sign-out, use '+destination+' once for new switch-codex sessions. Keep Switchover running. Usage limits never trigger a switch.'
    : 'Off. Choose a one-time backup for new switch-codex sessions after sign-out. Usage limits never trigger a switch.';
  $('history').replaceChildren(...(s.history.length ? s.history.map(h=>el('li',{},
    el('span',{textContent:(h.automatic ? 'After sign-out, Switchover selected ' : 'You switched to ')+(s.accounts.find(a=>a.id===h.to)?.name || 'a disconnected account')+'.'}),
    el('time',{textContent:when(h.at)}))) : [el('li',{className:'empty',textContent:'No switches yet.'})]));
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
function chooseBackup() {
  const active=s.accounts[0];
  const choices=s.accounts.slice(1).filter(a=>active?.eligible && a.eligible);
  dialog.replaceChildren(el('div',{className:'heading'},el('h2',{id:'title',textContent:'Choose a backup'}),
    button('Cancel','text',()=>dialog.close(),'cancelBackup')),
    el('p',{textContent:'If '+(active?.name || 'your account')+' signs out, use the account you choose below for future switch-codex sessions.'}),
    el('p',{className:'problem',textContent:'Switchover checks every two minutes while open or in the tray. It switches once and turns off. Running sessions stay unchanged. Limits and network errors never trigger a switch.'}),
    ...choices.map(a=>action('Use '+a.name+(a.workspace ? ' · '+a.workspace : '')+' as backup','auto:'+a.id+':'+s.revision,'quiet backup')),
    ...(!choices.length ? [el('p',{className:'problem',textContent:s.accounts.length<2
      ? 'Connect another account to choose a backup.'
      : s.accounts.some(a=>a.blocked) ? 'A usage limit is active. Wait for the reset and check again.'
      : 'Usage is unavailable. Check your connection or reconnect a signed-out account, then check again.'}),
      action(s.accounts.length<2 ? 'Connect another' : 'Check now',s.accounts.length<2 ? 'connect' : 'refresh')] : []));
  dialog.showModal();
}
$('switching').onclick=event=>{
  event.preventDefault();
  if (!s || s.busy || s.step!=='accounts') return;
  if (s.automatic) send('autoOff');
  else chooseBackup();
};
function settings() {
  if (!s) return;
  const themes = ['system','light','dark'].map(k=>action(k[0].toUpperCase()+k.slice(1),'theme:'+k,k===s.theme ? 'quiet' : 'text',s.busy));
  dialog.replaceChildren(el('div',{className:'heading'},el('h2',{id:'title',textContent:'Settings'}),
    button('Close','text',()=>dialog.close(),'close')),
    el('div',{className:'themes'},...themes),
    el('p',{className:'problem',textContent:'New switch-codex sessions use your selected account. Paste the command in PowerShell in your project folder. Keep Switchover running for sign-out checks. Running sessions and other apps stay unchanged. Copy the command again after an update.'}),
    action('Copy PowerShell command','copyCommand'),
    action('Copy executable path','copyPath','text'),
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
    else if (pending()) send('cancel');
    else { confirming=null; render(); }
  }
});
chrome.webview.addEventListener('message',({data})=>{
  s=data;
  confirming=null;
  frame();
  render();
  if (tray) return;
  const message=['failed','unavailable'].includes(s.step) ? '' : s.message;
  const error=/couldn|could not|failed|busy|unable|check your|before removing/i.test(message);
  showError(error ? message : '');
  clearTimeout(timer);
  $('notice').textContent=error ? '' : message;
  timer=setTimeout(()=>$('notice').textContent='',4000);
});
document.body.className=tray ? 'tray' : '';
send('ready');
