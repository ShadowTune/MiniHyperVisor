// Runs on libvirt's pretend hypervisor, which forgets everything on disconnect.
#include "hypervisor.hpp"
#include <iostream>
#include <stdexcept>
#include <string>

static int failures = 0;

static void expect(bool condition, const std::string& what) {
    if (!condition) {
        std::cerr << "FAILED: " << what << '\n';
        ++failures;
    }
}

template <typename Action>
static void expectError(Action action, const std::string& what) {
    try {
        action();
        expect(false, what);
    } catch (const std::exception&) {
    }
}

int main() {
    mh::Hypervisor hv("test:///default", false);
    const auto state = [&](const std::string& name) -> std::string {
        for (const auto& vm : hv.machines())
            if (vm.name == name) return vm.state;
        return "absent";
    };
    const mh::VmSpec spec{"web", 1, 512, 1, "", true};

    hv.create(spec);
    expect(state("web") == "shut off", "new VM is shut off");
    expectError([&] { hv.create(spec); }, "duplicate name is rejected");
    hv.start("web");
    expect(state("web") == "running", "start");
    hv.restart("web");
    expectError([&] { hv.remove("web", true); }, "running VM is not deleted");
    hv.stop("web", true);
    expect(state("web") == "shut off", "forced stop");
    hv.remove("web", false);
    expect(state("web") == "absent", "delete");
    expectError([&] { hv.create(spec); }, "kept disk is not overwritten");

    hv.create({"offline", 1, 512, 1, "", false});
    expect(state("offline") == "shut off", "VM without network");

    hv.create({"db", 1, 512, 1, "", true});
    hv.remove("db", true);
    hv.create({"db", 1, 512, 1, "", true});  // works only if the disk was removed
    expectError([&] { hv.start("missing"); }, "unknown VM");
    expectError([&] { hv.create({"bad name<", 1, 512, 1, "", true}); }, "bad name");
    expectError([&] { hv.create({"big", 0, 512, 1, "", true}); }, "zero vCPUs");
    return failures == 0 ? 0 : 1;
}
