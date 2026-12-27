#pragma once
<<<<<<< HEAD
#include "spec.hpp"
#include <memory>
#include <stdexcept>
=======
#include <memory>
>>>>>>> baa021e4086209d0f3bed3870bc718641a551eb0
#include <string>
#include <vector>

struct _virConnect;  // libvirt's connection type, kept out of this header

namespace mh {

<<<<<<< HEAD
// Separate types let callers tell these two cases apart from other failures.
struct NotFound : std::runtime_error { using std::runtime_error::runtime_error; };
struct Conflict : std::runtime_error { using std::runtime_error::runtime_error; };

=======
>>>>>>> baa021e4086209d0f3bed3870bc718641a551eb0
struct Host {
    unsigned cpus = 0;
    unsigned long memoryMiB = 0;
};

struct VirtualMachine {
    std::string name;
    std::string state;
    unsigned vcpus = 0;
    unsigned long memoryMiB = 0;
<<<<<<< HEAD
    unsigned long long cpuTimeNs = 0;  // total CPU time used since it started
};

// Connection to a hypervisor. Errors are thrown as std::runtime_error.
class Hypervisor {
public:
    explicit Hypervisor(const std::string& uri, bool readOnly = true);
=======
};

// Read-only connection to a hypervisor. Errors are thrown as std::runtime_error.
class Hypervisor {
public:
    explicit Hypervisor(const std::string& uri);
>>>>>>> baa021e4086209d0f3bed3870bc718641a551eb0

    Host host() const;
    std::vector<VirtualMachine> machines() const;  // sorted by name

<<<<<<< HEAD
    void create(const VmSpec& spec);
    void start(const std::string& name);
    void stop(const std::string& name, bool force);
    void restart(const std::string& name);
    void remove(const std::string& name, bool removeDisk);

=======
>>>>>>> baa021e4086209d0f3bed3870bc718641a551eb0
private:
    std::unique_ptr<_virConnect, void (*)(_virConnect*)> connection_;
};

}  // namespace mh
