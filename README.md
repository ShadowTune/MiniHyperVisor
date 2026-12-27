# MiniHypervisor

A management layer for KVM/QEMU virtual machines. It uses libvirt to control the
hypervisor; it is not a hypervisor written from scratch.

## Status

<<<<<<< HEAD
- [x] C++ agent: host resources and VM list
- [x] VM create, start, stop, restart, delete
- [x] ASP.NET Core management API
- [x] Live dashboard
=======
- [x] C++ agent: host resources and VM list (read-only)
- [ ] VM create, start, stop, restart, delete
- [ ] ASP.NET Core management API
- [ ] Live dashboard
>>>>>>> baa021e4086209d0f3bed3870bc718641a551eb0
- [ ] Console output
- [ ] Persistence, users and quotas
- [ ] Multi-host scheduler

## Planned architecture

    Dashboard -> ASP.NET Core API -> C++ agent -> libvirt -> QEMU/KVM

## Build and test (Ubuntu)

    sudo apt install build-essential cmake pkg-config libvirt-dev
    cmake -S agent -B build
    cmake --build build
    ctest --test-dir build --output-on-failure

## Run

    ./build/mh-agent --uri test:///default   # pretend hypervisor
    ./build/mh-agent                         # real one, needs libvirt and KVM
<<<<<<< HEAD
    ./build/mh-agent list --json

## Manage a VM

    ./build/mh-agent create demo --vcpus 1 --memory 1024 --disk 10 --iso /var/lib/libvirt/images/installer.iso
    ./build/mh-agent start demo
    ./build/mh-agent stop demo            # asks the guest to shut down
    ./build/mh-agent stop demo --force    # cuts the power
    ./build/mh-agent delete demo --yes --delete-disk

## Management API

Needs the .NET 10 SDK and a built agent. It listens on this machine only.

    export MH_API_KEY=$(openssl rand -hex 16)
    dotnet run --project api --no-launch-profile -- --urls http://localhost:5090

In a second terminal, with the same MH_API_KEY set:

    curl -H "X-Api-Key: $MH_API_KEY" http://localhost:5090/api/machines
    ./api/smoke-test.sh      # creates and deletes a VM called "smoke"

| Method | Path | Action |
|---|---|---|
| GET | /api/machines | host and VM list |
| POST | /api/machines | create (name, vcpus, memoryMiB, diskGiB, iso) |
| POST | /api/machines/{name}/start | start |
| POST | /api/machines/{name}/stop?force=true | stop |
| POST | /api/machines/{name}/restart | restart |
| DELETE | /api/machines/{name}?deleteDisk=true | delete |

Settings: MH_API_KEY (required), MH_URI, MH_AGENT, MH_ISO_DIR.

## Dashboard

Start the API, open http://localhost:5090 and enter your API key. Readings arrive over
SignalR every 2 seconds. CPU use is the share of each VM's own virtual CPUs.

![Dashboard](docs/dashboard.png)

api/wwwroot/lib/signalr.min.js is Microsoft's @microsoft/signalr 10.0.11 (MIT licence).

## Public demo

docs/ is a static copy of the dashboard with simulated data. It has no server and
controls nothing. After changing the dashboard, rebuild it with `python3 demo/build.py`.

To publish it on GitHub Pages: Settings, Pages, Deploy from a branch, main, /docs.

## Deploy the web demo on Vercel

Dockerfile.vercel runs the API and dashboard in demo mode (MH_DEMO=true): no API key,
and simulated machines in place of libvirt. Import the repository in Vercel and set the
environment variable PORT=8080.

Demo state is shared by all visitors on a server instance and resets when it restarts.

## Current limits

- VMs have no network interface yet.
- CPU charts cover only the time the page has been open.
- One shared API key; user accounts are not implemented yet.
- The screen is reachable over VNC from this machine only (for example with virt-viewer).
- Without an installed operating system, a VM cannot shut down gracefully; use --force.
=======
    ./build/mh-agent --json
>>>>>>> baa021e4086209d0f3bed3870bc718641a551eb0
