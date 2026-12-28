# MiniHypervisor

A management layer for KVM/QEMU virtual machines. It uses libvirt to control the
hypervisor; it is not a hypervisor written from scratch.

## Status

- [x] C++ agent: host resources and VM list
- [x] VM create, start, stop, restart, delete
- [x] ASP.NET Core management API
- [x] Live dashboard
- [x] Console output
- [x] VM networking (NAT) and IP addresses
- [ ] Persistence, users and quotas
- [x] Multi-host scheduler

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

    curl -H "X-Api-Key: $MH_API_KEY" http://localhost:5090/rest/machines
    ./api/smoke-test.sh      # creates and deletes a VM called "smoke"

| Method | Path | Action |
|---|---|---|
| GET | /rest/machines | host and VM list |
| POST | /rest/machines | create (name, vcpus, memoryMiB, diskGiB, iso) |
| POST | /rest/machines/{name}/start | start |
| POST | /rest/machines/{name}/stop?force=true | stop |
| POST | /rest/machines/{name}/restart | restart |
| DELETE | /rest/machines/{name}?deleteDisk=true | delete |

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

## Console

The dashboard streams a running VM's serial console (view only, from the moment it is
opened). From a terminal: `./build/mh-agent console NAME`. To try it without an operating
system, tests/guest/run.sh creates a tiny VM that prints a line every second
(needs nasm, qemu-utils and libvirt-clients).

## Continuous integration

.github/workflows/ci.yml builds and tests the agent, builds the API, runs the API checks in
demo mode, checks that docs/ is current and builds the Vercel Docker image.

## Accounts

Anyone who can open the dashboard sees the live statistics without signing in, but not IP
addresses, consoles or the activity log, and cannot change anything. Set MH_PUBLIC_VIEW=false
to require sign-in. Accounts are needed only to manage VMs, or to view with sign-in required.

Create accounts from the terminal. The password is typed, not passed as an argument.

    dotnet run --project api --no-launch-profile -- add-user alice admin
    dotnet run --project api --no-launch-profile -- add-user bob viewer

The "user" role can create and manage only their own VMs, within limits on VM count, vCPUs,
memory and disk (default 3, 4, 4096 MiB, 50 GiB). Set others like this:

    dotnet run --project api --no-launch-profile -- add-user carol user 2 2 2048 20

Ownership is stored in owners.json. api/quota-test.sh checks it against a real libvirt.

Admins can do everything. Viewers can watch but cannot change VMs or open consoles.
Accounts are stored in users.json (hashed passwords, ignored by Git). Scripts can still
use MH_API_KEY, which has admin rights. api/auth-test.sh checks sign-in and roles.
Run the dashboard only on localhost or behind HTTPS.

## Several hosts and history

    export MH_HOSTS="local=qemu:///system,lab=qemu+ssh://you@lab-pc/system"

Each remote host needs libvirt and SSH key login without a password prompt. A new VM goes to
the reachable host with the most unallocated memory that fits it. Creating is paused while
any host is unreachable. ISO files must exist at the same path on the API machine and hosts.
Changes are recorded in history.jsonl. Admins see all of them, users see their own actions
and anything done to their machines, and viewers see none.

## Current limits

- Networking uses only libvirt's "default" NAT network. VMs are not reachable from your LAN.
- CPU charts cover only the time the page has been open.
- Accounts, ownership and history are kept in files, not a database.
- Multiple hosts have been tested with simulated hosts, not two physical computers.
- The screen is reachable over VNC from this machine only (for example with virt-viewer).
- Without an installed operating system, a VM cannot shut down gracefully; use --force.
