#include "format.hpp"
#include <iostream>
#include <string>

static int failures = 0;

static void expect(bool condition, const std::string& what) {
    if (!condition) {
        std::cerr << "FAILED: " << what << '\n';
        ++failures;
    }
}

int main() {
    using namespace mh;
    expect(jsonEscape("a\"b\\c") == "a\\\"b\\\\c", "quotes and backslashes");
    expect(jsonEscape("a\nb") == "a\\u000ab", "control characters");
    expect(toJson({2, 1024}, {}) ==
               "{\"host\":{\"cpus\":2,\"memoryMiB\":1024},\"machines\":[]}",
           "host with no machines");
    expect(toJson({2, 1024}, {{"web", "running", 1, 512, 0, "192.168.122.10", "abc"}}).find("\"name\":\"web\"") !=
               std::string::npos,
           "machine name in JSON");
    expect(toTable({2, 1024}, {}).find("(no virtual machines)") != std::string::npos,
           "empty table message");
    expect(toJson({2, 1024}, {{"web", "running", 1, 512, 0, "192.168.122.10", "abc"}})
               .find("\"ip\":\"192.168.122.10\"") != std::string::npos,
           "IP address in JSON");
    return failures == 0 ? 0 : 1;
}
