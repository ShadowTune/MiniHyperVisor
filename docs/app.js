'use strict';

const $ = id => document.getElementById(id);
const history = new Map();   // VM name -> recent CPU percentages
const POINTS = 60;           // 60 readings x 2 seconds = 2 minutes
let quota = null;       // set only for limited users
let connection = null;

function setStatus(text, kind = '') {
  $('status').textContent = text;
  $('status').className = 'pill ' + kind;
}

async function call(method, path, body) {
  $('message').textContent = '';
  const response = await fetch('/rest/machines' + path, {
    method,
    headers: { 'X-Requested-With': 'dashboard', ...(body && { 'Content-Type': 'application/json' }) },
    body: body && JSON.stringify(body),
  });
  if (!response.ok) {
    const problem = await response.json().catch(() => ({}));
    throw new Error(problem.detail || `Request failed (${response.status})`);
  }
  return response;
}

async function act(method, path, question) {
  if (question && !confirm(question)) return;
  try { await call(method, path); }
  catch (error) { $('message').textContent = error.message; }
}

// Builds elements with textContent, so names are never interpreted as HTML.
function element(tag, text) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  return node;
}

function chart(values) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 180 32');
  svg.setAttribute('aria-hidden', 'true');
  const line = document.createElementNS(ns, 'polyline');
  const step = 180 / (POINTS - 1);
  const start = POINTS - values.length;   // newest reading stays at the right edge
  line.setAttribute('points',
    values.map((v, i) => `${(start + i) * step},${31 - v * 0.3}`).join(' '));
  svg.append(line);
  return svg;
}

function row(vm) {
  const tr = element('tr');
  const values = history.get(vm.name) || [];
  values.push(vm.cpuPercent);
  if (values.length > POINTS) values.shift();
  history.set(vm.name, values);

  const usage = element('td');
  const value = element('span', `${vm.cpuPercent}%`);
  value.className = 'value';
  usage.append(chart(values), value);

  const off = vm.state === 'shut off';
  const id = encodeURIComponent(vm.name);
  const actions = element('td');
  const button = (label, enabled, method, path, question, style = '') => {
    const b = element('button', label);
    b.disabled = !enabled;
    b.className = 'admin ' + style;
    b.onclick = () => act(method, path, question);
    actions.append(b);
  };
  const view = element('button', 'Console');
  view.disabled = off;
  view.className = 'admin';
  view.onclick = () => openConsole(vm.name);
  actions.append(view);
  button('Start', off, 'POST', `/${id}/start`);
  button('Shut down', !off, 'POST', `/${id}/stop`);
  button('Restart', !off, 'POST', `/${id}/restart`);
  button('Force off', !off, 'POST', `/${id}/stop?force=true`,
         `Cut the power to ${vm.name}? Unsaved data in the VM may be lost.`, 'danger');
  button('Delete', off, 'DELETE', `/${id}`,
         quota ? `Delete ${vm.name} and its disk? This cannot be undone.`
               : `Delete ${vm.name}? Its disk file is kept.`, 'danger');

  const ip = element('td', vm.ip || '–');
  ip.className = 'private';
  const host = element('td', vm.host);
  host.className = 'multi';
  tr.append(element('td', vm.name), host, element('td', vm.state), element('td', vm.vcpus),
            element('td', `${vm.memoryMiB} MiB`),
            ip, usage, actions);
  return tr;
}

function render({ host, machines, hosts = [] }) {
  document.body.classList.toggle('single', hosts.length < 2);
  const offline = hosts.filter(h => !h.online).map(h => h.name);
  const active = machines.filter(vm => vm.state !== 'shut off');
  const sum = key => active.reduce((total, vm) => total + vm[key], 0);
  $('total').textContent = machines.length;
  $('running').textContent = `${active.length} not shut off`;
  $('cpus').textContent = sum('vcpus');
  $('hostCpus').textContent = `host has ${host.cpus} CPUs`;
  $('memory').textContent = `${sum('memoryMiB')} MiB`;
  $('hostMemory').textContent = `host has ${host.memoryMiB} MiB`;
  $('quota').hidden = !quota;
  if (quota)
    $('quota').textContent = `Your quota: ${machines.length} of ${quota.machines} machines, ` +
      `${machines.reduce((t, vm) => t + vm.vcpus, 0)} of ${quota.vcpus} vCPUs, ` +
      `${machines.reduce((t, vm) => t + vm.memoryMiB, 0)} of ${quota.memoryMiB} MiB memory. ` +
      `Disk limit: ${quota.diskGiB} GiB in total.`;
  $('machines').replaceChildren(...machines.map(row));
  $('empty').hidden = machines.length > 0;
  for (const name of history.keys())
    if (!machines.some(vm => vm.name === name)) history.delete(name);
  if (offline.length) setStatus(`Unreachable: ${offline.join(', ')}`, 'bad');
  else setStatus('Live', 'good');
}

async function loadHistory() {
  if (document.body.classList.contains('viewer')) return;   // not allowed to read it
  const response = await fetch('/rest/history');
  if (!response.ok) return;
  $('history').replaceChildren(...(await response.json()).map(event => {
    const tr = element('tr');
    tr.append(element('td', new Date(event.time).toLocaleString()), element('td', event.user),
              element('td', event.action), element('td', event.machine));
    return tr;
  }));
}

let historyTimer = null;

async function connect() {
  if (connection) {   // signing in replaces the visitor's connection
    connection.onclose(() => {});
    await connection.stop();
  }
  // The demo goes straight to WebSockets, so one connection stays on one server instance.
  const options = window.MH_DEMO
    ? { skipNegotiation: true, transport: signalR.HttpTransportType.WebSockets }
    : {};   // the session cookie is sent automatically
  connection = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/machines', options)
    .withAutomaticReconnect()
    .build();
  connection.on('snapshot', render);
  connection.on('unavailable', () => setStatus('Hypervisor unavailable', 'bad'));
  connection.onreconnecting(() => setStatus('Reconnecting', 'bad'));
  connection.onreconnected(() => setStatus('Live', 'good'));
  connection.onclose(() => setStatus('Disconnected. Reload the page.', 'bad'));
  try {
    await connection.start();
    $('login').hidden = true;
    $('dashboard').hidden = false;
    setStatus('Waiting for data');
    loadHistory();
    historyTimer ??= setInterval(loadHistory, 5000);
  } catch {
    setStatus(window.MH_DEMO ? 'Could not connect. Reload the page.'
                             : 'Could not connect. Reload the page.', 'bad');
  }
}

// Hides controls a viewer may not use. The server enforces this as well.
function signedIn(user) {
  quota = user.quota;
  document.body.classList.remove('guest');
  $('signin').hidden = true;
  document.body.classList.toggle('viewer', user.role === 'viewer');
  $('logout').hidden = false;
  connect();
}

function post(url, body) {
  return fetch(url, {
    method: 'POST',
    headers: { 'X-Requested-With': 'dashboard', 'Content-Type': 'application/json' },
    body: body && JSON.stringify(body),
  });
}

$('login').onsubmit = async event => {
  event.preventDefault();
  const response = await post('/rest/login', Object.fromEntries(new FormData(event.target)));
  event.target.elements.password.value = '';
  if (response.ok) signedIn(await response.json());
  else setStatus(response.status === 429 ? 'Too many attempts. Wait a minute.'
                                         : 'Wrong username or password.', 'bad');
};

$('logout').onclick = async () => {
  await post('/rest/logout');
  location.reload();
};

if (window.MH_DEMO) {
  $('login').hidden = true;
  $('banner').hidden = false;
  connect();
} else {
  // Reloading the page keeps an existing session. Otherwise, watch as a visitor.
  fetch('/rest/me').then(async response => {
    if (response.ok) signedIn(await response.json());
    else if (window.MH_PUBLIC) watch();
  });
}

function watch() {
  document.body.classList.add('viewer', 'guest');
  $('login').hidden = true;
  $('signin').hidden = false;
  connect();
}

$('signin').onclick = () => { $('login').hidden = !$('login').hidden; };

let consoleStream = null;

function closeConsole() {
  if (consoleStream) consoleStream.dispose();   // also stops the process on the server
  consoleStream = null;
  $('console').hidden = true;
}

function openConsole(name) {
  closeConsole();
  const output = $('consoleText');
  output.textContent = '';
  $('consoleTitle').textContent = `Console: ${name}`;
  $('console').hidden = false;
  const append = text => {
    // Remove terminal colour and cursor codes, and keep only recent output.
    const clean = text.replace(/\x1b\[[0-9;?]*[A-Za-z]/g, '').replace(/\r/g, '');
    output.textContent = (output.textContent + clean).slice(-20000);
    output.scrollTop = output.scrollHeight;
  };
  consoleStream = connection.stream('ConsoleOutput', name).subscribe({
    next: append,
    complete: () => append('\n[console closed]\n'),
    error: error => append(`\n[${error.message}]\n`),
  });
}

$('consoleClose').onclick = closeConsole;

$('create').onsubmit = async event => {
  event.preventDefault();
  const fields = Object.fromEntries(new FormData(event.target));
  try {
    await call('POST', '', {
      name: fields.name,
      vcpus: Number(fields.vcpus),
      memoryMiB: Number(fields.memoryMiB),
      diskGiB: Number(fields.diskGiB),
      iso: fields.iso || null,
      network: 'network' in fields,   // unchecked boxes are left out of the form data
    });
    event.target.reset();
  } catch (error) {
    $('message').textContent = error.message;
  }
};
