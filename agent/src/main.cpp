#include "format.hpp"
#include "hypervisor.hpp"
#include <algorithm>
#include <exception>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {

const char* const usage =
    "usage: mh-agent [--uri URI] <command>\n"
    "  list [--json]\n"
    "  create NAME [--vcpus N] [--memory MiB] [--disk GiB] [--iso /path.iso] [--no-network]\n"
    "  start NAME\n"
    "  stop NAME [--force]\n"
    "  restart NAME\n"
    "  delete NAME --yes [--delete-disk]\n"
    "  console NAME\n";

unsigned long number(const std::string& text) {
    if (text.empty() || text.size() > 7 ||
        text.find_first_not_of("0123456789") != std::string::npos)
        throw std::invalid_argument("not a valid number: " + text);
    return std::stoul(text);
}

}  // namespace

int main(int argc, char* argv[]) {
    std::string uri = "qemu:///system";  // the real hypervisor
    bool json = false, force = false, yes = false, deleteDisk = false;
    mh::VmSpec spec;
    std::vector<std::string> words;

    try {
        std::vector<std::string> options;
        for (int i = 1; i < argc; ++i) {
            const std::string arg = argv[i];
            if (arg.rfind("--", 0) != 0) { words.push_back(arg); continue; }
            if (arg == "--help") { std::cout << usage; return 0; }
            options.push_back(arg);
            if (arg == "--json") json = true;
            else if (arg == "--force") force = true;
            else if (arg == "--yes") yes = true;
            else if (arg == "--delete-disk") deleteDisk = true;
            else if (arg == "--no-network") spec.network = false;
            else if (i + 1 >= argc) throw std::invalid_argument("missing value or unknown option: " + arg);
            else if (arg == "--uri") uri = argv[++i];
            else if (arg == "--vcpus") spec.vcpus = static_cast<unsigned>(number(argv[++i]));
            else if (arg == "--memory") spec.memoryMiB = number(argv[++i]);
            else if (arg == "--disk") spec.diskGiB = number(argv[++i]);
            else if (arg == "--iso") spec.isoPath = argv[++i];
            else throw std::invalid_argument("unknown option: " + arg);
        }

        const std::string command = words.empty() ? "list" : words[0];
        const std::vector<std::string> commands = {"list", "create", "start", "stop", "restart", "delete", "console"};
        if (std::find(commands.begin(), commands.end(), command) == commands.end() ||
            words.size() > 2 || (command != "list" && words.size() != 2) ||
            (command == "list" && words.size() > 1))
            throw std::invalid_argument("unknown command or wrong number of arguments");
        if (command == "delete" && !yes)
            throw std::invalid_argument("delete needs --yes to confirm");

        mh::Hypervisor hypervisor(uri, command == "list");
        if (command == "list") {
            const auto host = hypervisor.host();
            const auto machines = hypervisor.machines();
            std::cout << (json ? mh::toJson(host, machines) + "\n"
                               : mh::toTable(host, machines));
            return 0;
        }

        const std::string& name = words[1];
        if (command == "console") {
            hypervisor.console(name, [](const char* data, std::size_t size) {
                std::cout.write(data, static_cast<std::streamsize>(size)).flush();
            });
            return 0;
        }
        if (command == "create") { spec.name = name; hypervisor.create(spec); }
        else if (command == "start") hypervisor.start(name);
        else if (command == "stop") hypervisor.stop(name, force);
        else if (command == "restart") hypervisor.restart(name);
        else hypervisor.remove(name, deleteDisk);
        std::cout << command << " " << name << ": ok\n";
    } catch (const std::invalid_argument& error) {
        std::cerr << "error: " << error.what() << '\n' << usage;
        return 2;
    } catch (const mh::NotFound& error) {
        std::cerr << "error: " << error.what() << '\n';
        return 3;
    } catch (const mh::Conflict& error) {
        std::cerr << "error: " << error.what() << '\n';
        return 4;
    } catch (const std::exception& error) {
        std::cerr << "error: " << error.what() << '\n';
        return 1;
    }
    return 0;
}
