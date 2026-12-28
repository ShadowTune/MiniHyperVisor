'use strict';
// Stands in for the server: simulated VMs that live only in this browser tab.
(() => {
  const host = { cpus: 8, memoryMiB: 16384 };
  let address = 10;
  const vm = (name, state, vcpus, memoryMiB, network = true) => ({
    name, state, vcpus, memoryMiB, cpuPercent: 0,
    address: network ? `192.168.122.${address++}` : '',
  });
  const machines = [
    vm('web-server', 'running', 2, 2048),
    vm('database', 'running', 4, 4096),
    vm('build-runner', 'shut off', 2, 2048),
  ];
  let onSnapshot = () => {};
  const events = [];

  function publish() {
    for (const m of machines) {
      // A random walk, so the charts move like real load.
      const next = (m.cpuPercent || 20) + (Math.random() - 0.5) * 12;
      m.cpuPercent = m.state === 'running' ? Math.round(Math.min(95, Math.max(2, next)) * 10) / 10 : 0;
    }
    machines.sort((a, b) => a.name.localeCompare(b.name));
    onSnapshot({ host, machines: machines.map(m => ({ ...m, ip: m.state === 'running' ? m.address : '' })) });
  }

  const reply = (status, detail) =>
    new Response(status === 204 ? null : JSON.stringify({ detail }), { status });

  // Answers the same requests, with the same status codes, as the real API.
  window.fetch = async (url, { method = 'GET', body } = {}) => {
    const { pathname, searchParams } = new URL(url, 'http://demo');
    if (pathname === '/rest/history') return new Response(JSON.stringify(events), { status: 200 });
    const record = (action, machine) =>
      events.unshift({ time: new Date().toISOString(), user: 'visitor', action, machine });
    const [name, action] = pathname.replace('/rest/machines', '').split('/').filter(Boolean)
      .map(decodeURIComponent);

    if (!name) {
      const request = JSON.parse(body);
      if (machines.some(m => m.name === request.name))
        return reply(409, `a virtual machine named ${request.name} already exists`);
      if (machines.length >= 10) return reply(409, 'the demo is limited to 10 machines');
      machines.push(vm(request.name, 'shut off', request.vcpus, request.memoryMiB, request.network));
      record('create', request.name);
      publish();
      return reply(201);
    }

    const index = machines.findIndex(m => m.name === name);
    if (index < 0) return reply(404, `no virtual machine named ${name}`);
    const machine = machines[index];
    const running = machine.state === 'running';
    if (method === 'DELETE') {
      if (running) return reply(409, `${name} is running; stop it first`);
      machines.splice(index, 1);
    } else if (action === 'start') {
      if (running) return reply(409, `${name} is already running`);
      machine.state = 'running';
    } else {
      if (!running) return reply(409, `${name} is not running`);
      if (action === 'stop') machine.state = 'shut off';
      else machine.cpuPercent = searchParams.has('force') ? 0 : 60;  // restart: brief spike
    }
    record(method === 'DELETE' ? 'delete' : searchParams.has('force') ? 'force off' : action, name);
    publish();
    return reply(204);
  };

  window.signalR = {
    HttpTransportType: {},
    HubConnectionBuilder: class {
      withUrl() { return this; }
      withAutomaticReconnect() { return this; }
      build() {
        return {
          stream(method, name) {
            return {
              subscribe(observer) {
                let tick = 0;
                const timer = setInterval(() => observer.next(`${name}: heartbeat ${++tick}\n`), 1000);
                return { dispose: () => clearInterval(timer) };
              },
            };
          },
          on(event, handler) { if (event === 'snapshot') onSnapshot = handler; },
          onreconnecting() {}, onreconnected() {}, onclose() {},
          async start() { setTimeout(publish, 0); setInterval(publish, 2000); },
        };
      }
    },
  };

  window.MH_DEMO = true;   // no sign-in here
})();
