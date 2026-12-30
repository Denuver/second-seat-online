// Closes the doors inside this PC. Programs of the owner listen on 127.0.0.1 and trust whoever knocks there: Steam, Discord, tools for developers.
// Windows Firewall does not look at such connections, the filtering platform under it does. Runs as SYSTEM next to the service.
//   seatmoat guard <SID of the friend> <their session> [<process of the service>]    works until its input closes
// One kind of line on the input: "games|<session of the owner>|<folder>|<folder>...". Programs of the owner that run out of these folders may be reached: the
// owner and the friend play the same game together on this PC. Each such line takes the place of the one before.
// The service itself stays reachable: it talks to the Sunshine in the friend's session.
//   seatmoat list <their session> [<session of the owner> <folder>...]                only prints what it would close
// All filters live in a dynamic session: when this process ends, however it ends, Windows removes them.
#define NOMINMAX
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <fwpmu.h>
#include <iphlpapi.h>
#include <sddl.h>
#include <algorithm>
#include <array>
#include <cstdio>
#include <map>
#include <set>
#include <string>
#include <vector>

// Who listens: an address (all zeros is every address of this PC) and a port. The address counts. Were only the ports compared, the friend could listen on the
// same port of 127.0.0.2 and so make it look like one of their own.
using Address = std::array<BYTE, 16>; struct Door { bool six; Address at; UINT16 port; bool operator<(const Door& o) const { return std::tie(six, at, port) < std::tie(o.six, o.at, o.port); } bool operator==(const Door& o) const { return six == o.six && at == o.at && port == o.port; } };
struct Doors { std::set<Door> tcp, udp; bool operator==(const Doors& o) const { return tcp == o.tcp && udp == o.udp; } };
struct Games { DWORD session = ~0u; std::vector<std::wstring> folders; };
static DWORD service = 0; static Games games;

template <class Table, class Get> std::vector<BYTE> read(Get get) { DWORD size = 0; std::vector<BYTE> b; DWORD r; do { b.resize(size + 4096); size = (DWORD)b.size(); r = get(b.data(), &size); } while (r == ERROR_INSUFFICIENT_BUFFER); if (r != NO_ERROR) b.assign(sizeof(Table), 0); return b; }

static Address address(const MIB_TCPROW_OWNER_PID& r) { Address a{}; memcpy(a.data(), &r.dwLocalAddr, 4); return a; }
static Address address(const MIB_UDPROW_OWNER_PID& r) { Address a{}; memcpy(a.data(), &r.dwLocalAddr, 4); return a; }
static Address address(const MIB_TCP6ROW_OWNER_PID& r) { Address a; memcpy(a.data(), r.ucLocalAddr, 16); return a; }
static Address address(const MIB_UDP6ROW_OWNER_PID& r) { Address a; memcpy(a.data(), r.ucLocalAddr, 16); return a; }

// The same game, started by the owner. The friend cannot put a program of theirs there: they may read these folders at most.
static bool game(DWORD pid, DWORD session) {
    if (games.folders.empty() || session != games.session) return false; HANDLE p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid); if (!p) return false;
    wchar_t path[2048]; DWORD n = 2048; bool got = QueryFullProcessImageNameW(p, 0, path, &n); CloseHandle(p); if (!got) return false;
    return std::any_of(games.folders.begin(), games.folders.end(), [&](const std::wstring& f) { return f.size() > 3 && n > f.size() && path[f.size()] == L'\\' && CompareStringOrdinal(path, (int)f.size(), f.c_str(), (int)f.size(), TRUE) == CSTR_EQUAL; });
}

template <class Table, class Get> void collect(Get get, DWORD session, bool six, std::set<Door>& others, std::map<DWORD, bool>& known) {
    auto b = read<Table>(get); auto t = (Table*)b.data();
    for (DWORD i = 0; i < t->dwNumEntries; i++) {
        auto& row = t->table[i]; DWORD pid = row.dwOwningPid, s = 0; if (!ProcessIdToSessionId(pid, &s)) s = 0; if (s == session || service && pid == service) continue;
        auto k = known.find(pid); if (k == known.end()) k = known.emplace(pid, game(pid, s)).first; if (!k->second) others.insert({six, address(row), ntohs((u_short)row.dwLocalPort)});
    }
}

// Everything that listens outside the friend's session, except the service and the games both play.
static Doors foreign(DWORD session) {
    Doors others; std::map<DWORD, bool> known;
    collect<MIB_TCPTABLE_OWNER_PID>([](void* p, DWORD* n) { return GetExtendedTcpTable(p, n, FALSE, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0); }, session, false, others.tcp, known);
    collect<MIB_TCP6TABLE_OWNER_PID>([](void* p, DWORD* n) { return GetExtendedTcpTable(p, n, FALSE, AF_INET6, TCP_TABLE_OWNER_PID_LISTENER, 0); }, session, true, others.tcp, known);
    collect<MIB_UDPTABLE_OWNER_PID>([](void* p, DWORD* n) { return GetExtendedUdpTable(p, n, FALSE, AF_INET, UDP_TABLE_OWNER_PID, 0); }, session, false, others.udp, known);
    collect<MIB_UDP6TABLE_OWNER_PID>([](void* p, DWORD* n) { return GetExtendedUdpTable(p, n, FALSE, AF_INET6, UDP_TABLE_OWNER_PID, 0); }, session, true, others.udp, known);
    return others;
}

// The ports for each address the friend could knock at. A program that listens on every address of version 6 is usually there for version 4 as well.
static std::map<Address, std::set<UINT16>> plan(const std::set<Door>& doors, bool six) { std::map<Address, std::set<UINT16>> by; const Address every{}; for (auto& d : doors) if (d.six == six || d.six && d.at == every) by[d.at].insert(d.port); auto e = by.find(every); if (e != by.end()) for (auto& b : by) if (b.first != every) for (auto p : e->second) b.second.erase(p); return by; }

static DWORD block(HANDLE engine, bool six, FWP_BYTE_BLOB* who, UINT8 protocol, const std::set<Door>& doors, std::vector<UINT64>& added) {
    const size_t Most = 200; wchar_t name[] = L"Second seat: programs of the owner"; const Address every{};
    for (auto& one : plan(doors, six)) {
        std::vector<UINT16> all(one.second.begin(), one.second.end()); FWP_BYTE_ARRAY16 long1; memcpy(long1.byteArray16, one.first.data(), 16); UINT32 short1; memcpy(&short1, one.first.data(), 4);
        for (size_t at = 0; at < all.size(); at += Most) {
            std::vector<FWPM_FILTER_CONDITION0> c(3); c.reserve(4 + Most);
            c[0].fieldKey = FWPM_CONDITION_ALE_USER_ID; c[0].matchType = FWP_MATCH_EQUAL; c[0].conditionValue.type = FWP_SECURITY_DESCRIPTOR_TYPE; c[0].conditionValue.sd = who;
            c[1].fieldKey = FWPM_CONDITION_FLAGS; c[1].matchType = FWP_MATCH_FLAGS_ALL_SET; c[1].conditionValue.type = FWP_UINT32; c[1].conditionValue.uint32 = FWP_CONDITION_FLAG_IS_LOOPBACK;
            c[2].fieldKey = FWPM_CONDITION_IP_PROTOCOL; c[2].matchType = FWP_MATCH_EQUAL; c[2].conditionValue.type = FWP_UINT8; c[2].conditionValue.uint8 = protocol;
            if (one.first != every) { FWPM_FILTER_CONDITION0 a{}; a.fieldKey = FWPM_CONDITION_IP_REMOTE_ADDRESS; a.matchType = FWP_MATCH_EQUAL; if (six) { a.conditionValue.type = FWP_BYTE_ARRAY16_TYPE; a.conditionValue.byteArray16 = &long1; } else { a.conditionValue.type = FWP_UINT32; a.conditionValue.uint32 = ntohl(short1); } c.push_back(a); }
            for (size_t i = at; i < std::min(all.size(), at + Most); i++) { FWPM_FILTER_CONDITION0 p{}; p.fieldKey = FWPM_CONDITION_IP_REMOTE_PORT; p.matchType = FWP_MATCH_EQUAL; p.conditionValue.type = FWP_UINT16; p.conditionValue.uint16 = all[i]; c.push_back(p); }
            FWPM_FILTER0 f{}; f.displayData.name = name; f.layerKey = six ? FWPM_LAYER_ALE_AUTH_CONNECT_V6 : FWPM_LAYER_ALE_AUTH_CONNECT_V4; f.subLayerKey = FWPM_SUBLAYER_UNIVERSAL; f.weight.type = FWP_EMPTY; f.action.type = FWP_ACTION_BLOCK; f.numFilterConditions = (UINT32)c.size(); f.filterCondition = c.data();
            UINT64 id = 0; DWORD r = FwpmFilterAdd0(engine, &f, nullptr, &id); if (r != ERROR_SUCCESS) return r; added.push_back(id);
        }
    }
    return ERROR_SUCCESS;
}

static std::wstring wide(const std::string& s) { int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0); std::wstring w(n, 0); MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), w.data(), n); return w; }

static Games told(const std::string& line) {
    std::vector<std::wstring> parts; for (size_t at = 0;;) { auto end = line.find('|', at); parts.push_back(wide(line.substr(at, end == std::string::npos ? end : end - at))); if (end == std::string::npos) break; at = end + 1; }
    Games g; if (parts.size() < 2 || parts[0] != L"games") return g; g.session = (DWORD)_wtoi(parts[1].c_str()); for (size_t i = 2; i < parts.size(); i++) if (parts[i].size() > 3) g.folders.push_back(parts[i]); return g;
}

// false: the service is gone
static bool hear(HANDLE in, std::string& text) {
    DWORD waiting = 0; if (!PeekNamedPipe(in, nullptr, 0, nullptr, &waiting, nullptr)) return false; if (!waiting) return true;
    std::string more(waiting, 0); DWORD got = 0; if (!ReadFile(in, more.data(), waiting, &got, nullptr)) return false; text.append(more, 0, got);
    for (size_t end; (end = text.find('\n')) != std::string::npos; text.erase(0, end + 1)) { auto line = text.substr(0, end); if (!line.empty() && line.back() == '\r') line.pop_back(); if (!line.compare(0, 6, "games|")) games = told(line); }
    if (text.size() > 65536) text.clear(); return true;
}

static int guard(const wchar_t* sid, DWORD session) {
    PSECURITY_DESCRIPTOR sd = nullptr; ULONG size = 0; std::wstring text = std::wstring(L"O:SYG:SYD:(A;;CC;;;") + sid + L")"; // CC is FWP_ACTRL_MATCH_FILTER
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(text.c_str(), SDDL_REVISION_1, &sd, &size)) { printf("error sid %lu\n", GetLastError()); return 1; } FWP_BYTE_BLOB who{size, (UINT8*)sd};
    FWPM_SESSION0 own{}; wchar_t title[] = L"Second seat"; own.displayData.name = title; own.flags = FWPM_SESSION_FLAG_DYNAMIC; HANDLE engine = nullptr; DWORD r = FwpmEngineOpen0(nullptr, RPC_C_AUTHN_WINNT, nullptr, &own, &engine); if (r != ERROR_SUCCESS) { printf("error open %lu\n", r); return 1; }
    HANDLE in = GetStdHandle(STD_INPUT_HANDLE); Doors closed; std::vector<UINT64> filters; bool first = true; std::string heard;
    while (true) {
        Doors now = foreign(session);
        if (first || !(now == closed)) {
            std::vector<UINT64> fresh; r = FwpmTransactionBegin0(engine, 0); if (r != ERROR_SUCCESS) { printf("error begin %lu\n", r); return 1; }
            for (auto id : filters) if (r == ERROR_SUCCESS) r = FwpmFilterDeleteById0(engine, id);
            for (bool six : {false, true}) { if (r == ERROR_SUCCESS) r = block(engine, six, &who, IPPROTO_TCP, now.tcp, fresh); if (r == ERROR_SUCCESS) r = block(engine, six, &who, IPPROTO_UDP, now.udp, fresh); }
            if (r == ERROR_SUCCESS) r = FwpmTransactionCommit0(engine); else FwpmTransactionAbort0(engine);
            if (r != ERROR_SUCCESS) { printf("error filter %lu\n", r); return 1; }
            filters = fresh; closed = now; if (first) { printf("ready %zu %zu\n", now.tcp.size(), now.udp.size()); fflush(stdout); first = false; }
        }
        for (int i = 0; i < 5; i++) { Sleep(100); auto was = games.folders.size(); if (!hear(in, heard)) return 0; if (games.folders.size() != was) break; }
    }
}

static void print(const char* what, const std::set<Door>& doors, bool six) { wchar_t text[64]; for (auto& b : plan(doors, six)) { InetNtopW(six ? AF_INET6 : AF_INET, b.first.data(), text, 64); for (auto p : b.second) printf("%s%s %ls %u\n", what, six ? "6" : "", text, p); } }

int wmain(int argc, wchar_t** argv) {
    if (argc == 5 && !wcscmp(argv[1], L"guard")) service = (DWORD)_wtoi(argv[4]);
    if ((argc == 4 || argc == 5) && !wcscmp(argv[1], L"guard")) return guard(argv[2], (DWORD)_wtoi(argv[3]));
    if (argc >= 3 && !wcscmp(argv[1], L"list")) { if (argc > 4) { games.session = (DWORD)_wtoi(argv[3]); games.folders.assign(argv + 4, argv + argc); } auto p = foreign((DWORD)_wtoi(argv[2])); for (bool six : {false, true}) { print("tcp", p.tcp, six); print("udp", p.udp, six); } return 0; }
    return 2;
}
