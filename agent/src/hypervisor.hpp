#pragma once
#include "spec.hpp"
#include <functional>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

struct _virConnect;  // libvirt's connection type, kept out of this header

namespace mh {

// Separate types let callers tell these two cases apart from other failures.
struct NotFound : std::runtime_error { using std::runtime_error::runtime_error; };
struct Conflict : std::runtime_error { using std::runtime_error::runtime_error; };

struct Host {
    unsigned cpus = 0;
    unsigned long memoryMiB = 0;
};

struct VirtualMachine {
    std::string name;
    std::string state;
    unsigned vcpus = 0;
    unsigned long memoryMiB = 0;
    unsigned long long cpuTimeNs = 0;  // total CPU time used since it started
    std::string ip;                    // empty until the network gives it one
    std::string uuid;                  // never reused, unlike the name
};

// Connection to a hypervisor. Errors are thrown as std::runtime_error.
class Hypervisor {
public:
    explicit Hypervisor(const std::string& uri, bool readOnly = true);

    Host host() const;
    std::vector<VirtualMachine> machines() const;  // sorted by name

    void create(const VmSpec& spec);
    void start(const std::string& name);
    void stop(const std::string& name, bool force);
    void restart(const std::string& name);
    void remove(const std::string& name, bool removeDisk);

    // Passes serial console output to `write` until the console closes.
    void console(const std::string& name,
                 const std::function<void(const char*, std::size_t)>& write);

private:
    std::unique_ptr<_virConnect, void (*)(_virConnect*)> connection_;
};

}  // namespace mh
