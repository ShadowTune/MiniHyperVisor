#include "hypervisor.hpp"
#include <libvirt/libvirt.h>
#include <libvirt/virterror.h>
#include <algorithm>
#include <cstdlib>
#include <stdexcept>

namespace mh {
namespace {

[[noreturn]] void fail(const std::string& what) {
    const virError* error = virGetLastError();
    const int code = error ? error->code : VIR_ERR_OK;
    const std::string message = what + ": " + virGetLastErrorMessage();
    if (code == VIR_ERR_NO_DOMAIN) throw NotFound(message);
    if (code == VIR_ERR_OPERATION_INVALID) throw Conflict(message);  // e.g. already running
    throw std::runtime_error(message);
}

// We report errors ourselves, so stop libvirt from also printing them.
void ignoreError(void*, virErrorPtr) {}

const char* stateName(int state) {
    switch (state) {
        case VIR_DOMAIN_RUNNING:     return "running";
        case VIR_DOMAIN_BLOCKED:     return "blocked";
        case VIR_DOMAIN_PAUSED:      return "paused";
        case VIR_DOMAIN_SHUTDOWN:    return "shutting down";
        case VIR_DOMAIN_SHUTOFF:     return "shut off";
        case VIR_DOMAIN_CRASHED:     return "crashed";
        case VIR_DOMAIN_PMSUSPENDED: return "suspended";
        default:                     return "unknown";
    }
}

using Domain = std::unique_ptr<virDomain, decltype(&virDomainFree)>;
using Pool = std::unique_ptr<virStoragePool, decltype(&virStoragePoolFree)>;
using Volume = std::unique_ptr<virStorageVol, decltype(&virStorageVolFree)>;

Domain findDomain(virConnectPtr connection, const std::string& name) {
    Domain domain(virDomainLookupByName(connection, name.c_str()), &virDomainFree);
    if (!domain) fail("no virtual machine named " + name);
    return domain;
}

// The storage pool "default" holds VM disks. It is set up if it does not exist.
Pool defaultPool(virConnectPtr connection) {
    Pool pool(virStoragePoolLookupByName(connection, "default"), &virStoragePoolFree);
    if (!pool) {
        const char* xml = "<pool type='dir'><name>default</name>"
                          "<target><path>/var/lib/libvirt/images</path></target></pool>";
        pool.reset(virStoragePoolDefineXML(connection, xml, 0));
        if (!pool) fail("could not set up the storage pool");
        virStoragePoolBuild(pool.get(), 0);  // fine if the directory already exists
        virStoragePoolSetAutostart(pool.get(), 1);
    }
    if (virStoragePoolIsActive(pool.get()) != 1 && virStoragePoolCreate(pool.get(), 0) != 0)
        fail("could not start the storage pool");
    return pool;
}

// "test" for the pretend hypervisor, otherwise KVM when available, else emulation.
std::string domainType(virConnectPtr connection) {
    const char* driver = virConnectGetType(connection);
    if (driver && std::string(driver) == "TEST") return "test";
    char* capabilities = virConnectGetDomainCapabilities(
        connection, nullptr, "x86_64", nullptr, "kvm", 0);
    const bool kvm = capabilities != nullptr;
    std::free(capabilities);
    return kvm ? "kvm" : "qemu";
}

// The IPv4 address that libvirt's DHCP server gave the VM, if any.
std::string ipAddress(virDomainPtr domain) {
    virDomainInterfacePtr* interfaces = nullptr;
    const int count = virDomainInterfaceAddresses(
        domain, &interfaces, VIR_DOMAIN_INTERFACE_ADDRESSES_SRC_LEASE, 0);
    std::string result;
    for (int i = 0; i < count; ++i) {
        for (unsigned a = 0; a < interfaces[i]->naddrs; ++a) {
            const auto& address = interfaces[i]->addrs[a];
            if (result.empty() && address.type == VIR_IP_ADDR_TYPE_IPV4) result = address.addr;
        }
        virDomainInterfaceFree(interfaces[i]);
    }
    std::free(interfaces);
    return result;
}

// New VMs need the "default" network, which may be installed but not started.
void ensureNetwork(virConnectPtr connection) {
    const std::unique_ptr<virNetwork, decltype(&virNetworkFree)> network(
        virNetworkLookupByName(connection, "default"), &virNetworkFree);
    if (!network) fail("the libvirt network 'default' is missing");
    if (virNetworkIsActive(network.get()) != 1 && virNetworkCreate(network.get()) != 0)
        fail("could not start the network 'default'");
    virNetworkSetAutostart(network.get(), 1);
}

std::string uuidOf(virDomainPtr domain) {
    char uuid[VIR_UUID_STRING_BUFLEN];
    return virDomainGetUUIDString(domain, uuid) == 0 ? uuid : "";
}

}  // namespace

Hypervisor::Hypervisor(const std::string& uri, bool readOnly)
    : connection_(nullptr, [](virConnectPtr c) { virConnectClose(c); }) {
    virSetErrorFunc(nullptr, ignoreError);
    connection_.reset(readOnly ? virConnectOpenReadOnly(uri.c_str())
                               : virConnectOpen(uri.c_str()));
    if (!connection_) fail("could not connect to " + uri);
}

Host Hypervisor::host() const {
    virNodeInfo info;
    if (virNodeGetInfo(connection_.get(), &info) != 0) fail("could not read host");
    return {info.cpus, info.memory / 1024};
}

std::vector<VirtualMachine> Hypervisor::machines() const {
    virDomainPtr* domains = nullptr;  // libvirt calls a VM a "domain"
    const int count = virConnectListAllDomains(connection_.get(), &domains, 0);
    if (count < 0) fail("could not list virtual machines");

    std::vector<VirtualMachine> result;
    for (int i = 0; i < count; ++i) {
        virDomainInfo info;
        // A VM can disappear between listing and reading it; skip it then.
        if (virDomainGetInfo(domains[i], &info) == 0) {
            result.push_back({virDomainGetName(domains[i]), stateName(info.state),
                              info.nrVirtCpu, info.memory / 1024, info.cpuTime,
                              info.state == VIR_DOMAIN_RUNNING ? ipAddress(domains[i]) : "",
                              uuidOf(domains[i])});
        }
        virDomainFree(domains[i]);
    }
    std::free(domains);

    std::sort(result.begin(), result.end(),
              [](const auto& a, const auto& b) { return a.name < b.name; });
    return result;
}

void Hypervisor::create(const VmSpec& spec) {
    validate(spec);
    virConnectPtr connection = connection_.get();
    if (Domain(virDomainLookupByName(connection, spec.name.c_str()), &virDomainFree))
        throw Conflict("a virtual machine named " + spec.name + " already exists");

    if (spec.network) ensureNetwork(connection);  // before creating anything

    const Pool pool = defaultPool(connection);
    const std::string volumeName = spec.name + ".qcow2";
    virStoragePoolRefresh(pool.get(), 0);
    if (Volume(virStorageVolLookupByName(pool.get(), volumeName.c_str()), &virStorageVolFree))
        throw Conflict("disk " + volumeName + " already exists; not overwriting it");

    const Volume volume(
        virStorageVolCreateXML(pool.get(), volumeXml(volumeName, spec.diskGiB).c_str(), 0),
        &virStorageVolFree);
    if (!volume) fail("could not create the disk");

    char* path = virStorageVolGetPath(volume.get());
    const std::string diskPath = path ? path : "";
    std::free(path);

    const Domain domain(
        virDomainDefineXML(connection,
                           domainXml(spec, domainType(connection), diskPath).c_str()),
        &virDomainFree);
    if (!domain) {
        const char* detail = virGetLastErrorMessage();
        const std::string reason = detail ? detail : "unknown error";
        virStorageVolDelete(volume.get(), 0);  // do not leave an orphaned disk
        throw std::runtime_error("could not define the virtual machine: " + reason);
    }
}

void Hypervisor::start(const std::string& name) {
    const Domain domain = findDomain(connection_.get(), name);
    if (virDomainCreate(domain.get()) != 0) fail("could not start " + name);
}

void Hypervisor::stop(const std::string& name, bool force) {
    const Domain domain = findDomain(connection_.get(), name);
    const int result = force ? virDomainDestroy(domain.get())  // cuts the power
                             : virDomainShutdown(domain.get());
    if (result != 0) fail("could not stop " + name);
}

void Hypervisor::restart(const std::string& name) {
    const Domain domain = findDomain(connection_.get(), name);
    if (virDomainReboot(domain.get(), 0) != 0) fail("could not restart " + name);
}

void Hypervisor::remove(const std::string& name, bool removeDisk) {
    virConnectPtr connection = connection_.get();
    const Domain domain = findDomain(connection, name);
    if (virDomainIsActive(domain.get()) != 0)
        throw Conflict(name + " is running; stop it first");

    // Find the disk before removing the VM, and only accept one that it really uses.
    Volume volume(nullptr, &virStorageVolFree);
    if (removeDisk) {
        const Pool pool = defaultPool(connection);
        virStoragePoolRefresh(pool.get(), 0);
        volume.reset(virStorageVolLookupByName(pool.get(), (name + ".qcow2").c_str()));
        char* path = volume ? virStorageVolGetPath(volume.get()) : nullptr;
        char* xml = virDomainGetXMLDesc(domain.get(), 0);
        const bool used = path && xml &&
            std::string(xml).find("'" + xmlEscape(path) + "'") != std::string::npos;
        std::free(path);
        std::free(xml);
        if (!used)
            throw std::runtime_error("no disk created for " + name + "; nothing was deleted");
    }

    if (virDomainUndefine(domain.get()) != 0) fail("could not delete " + name);
    if (volume && virStorageVolDelete(volume.get(), 0) != 0)
        fail(name + " was deleted, but its disk was not");
}

void Hypervisor::console(const std::string& name,
                         const std::function<void(const char*, std::size_t)>& write) {
    const Domain domain = findDomain(connection_.get(), name);
    const std::unique_ptr<virStream, decltype(&virStreamFree)> stream(
        virStreamNew(connection_.get(), 0), &virStreamFree);
    if (!stream || virDomainOpenConsole(domain.get(), nullptr, stream.get(), 0) != 0)
        fail("could not open the console of " + name);

    char buffer[4096];
    int count = 0;
    while ((count = virStreamRecv(stream.get(), buffer, sizeof buffer)) > 0)
        write(buffer, static_cast<std::size_t>(count));
    virStreamAbort(stream.get());
}

}  // namespace mh
