// Plays the friend's side with a drawn picture and looks at what seatlook.exe really shows. Needs neither the service nor a friend.
//   looktest <seatlook.exe> [folder for pictures of its window]
#define NOMINMAX
#include <windows.h>
#include <d3d11_1.h>
#include <dxgi1_2.h>
#include <winrt/base.h>
#include <cstdio>
#include <string>
#include <vector>
using winrt::com_ptr;

static int bad = 0; static std::wstring folder; static HWND w; static std::vector<DWORD> px; static int wide, high;
static void ok(bool good, const char* what) {
    printf("%s %s\n", good ? "ok  " : "FAILED", what); if (good) return; bad++; printf("     window %dx%d, along the middle:", wide, high); for (double x : {0.02, 0.23, 0.35, 0.65, 0.77, 0.98}) printf(" %06lx", px.empty() ? 0 : px[high / 4 * wide + (int)(x * (wide - 1))] & 0xffffff); puts("");
}

struct Sender {
    com_ptr<ID3D11Device> dev; com_ptr<ID3D11DeviceContext> x; com_ptr<ID3D11Texture2D> shared, drawn; winrt::handle ready, renewed, name;
    Sender(UINT cx, UINT cy) {
        ready.attach(CreateEventW(nullptr, FALSE, FALSE, L"Global\\SeatViewReady")); renewed.attach(CreateEventW(nullptr, FALSE, FALSE, L"Global\\SeatViewRenewed"));
        winrt::check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, dev.put(), nullptr, x.put()));
        std::vector<DWORD> p(cx * cy); for (UINT j = 0; j < cy; j++) for (UINT i = 0; i < cx; i++) p[j * cx + i] = j < cy / 2 ? i < cx / 2 ? 0xffff0000 : 0xff00ff00 : i < cx / 2 ? 0xff0000ff : 0xffffffff; // red, green, blue, white
        D3D11_TEXTURE2D_DESC d{}; d.Width = cx; d.Height = cy; d.MipLevels = d.ArraySize = d.SampleDesc.Count = 1; d.Format = DXGI_FORMAT_B8G8R8A8_UNORM; d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA s{p.data(), cx * 4, 0}; winrt::check_hresult(dev->CreateTexture2D(&d, &s, drawn.put())); d.MiscFlags = D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | D3D11_RESOURCE_MISC_SHARED_NTHANDLE; winrt::check_hresult(dev->CreateTexture2D(&d, nullptr, shared.put()));
        winrt::check_hresult(shared.as<IDXGIResource1>()->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, L"Global\\SeatViewFrame", name.put())); SetEvent(renewed.get());
    }
    void run(int ms) { auto key = shared.as<IDXGIKeyedMutex>(); for (auto end = GetTickCount64() + ms; GetTickCount64() < end; Sleep(1)) if (key->AcquireSync(0, 8) == S_OK) { x->CopyResource(shared.get(), drawn.get()); key->ReleaseSync(0); x->Flush(); SetEvent(ready.get()); } }
};

static void shoot(const wchar_t* name) {
    RECT r; GetClientRect(w, &r); wide = r.right; high = r.bottom; px.assign(wide * high, 0); HDC s = GetDC(nullptr), m = CreateCompatibleDC(s); BITMAPINFO b{}; b.bmiHeader = {sizeof(BITMAPINFOHEADER), wide, -high, 1, 32, BI_RGB}; void* bits; auto bmp = CreateDIBSection(m, &b, DIB_RGB_COLORS, &bits, nullptr, 0); auto old = SelectObject(m, bmp);
    PrintWindow(w, m, PW_CLIENTONLY | 2); GdiFlush(); memcpy(px.data(), bits, px.size() * 4);
    if (!folder.empty()) { FILE* f; if (!_wfopen_s(&f, (folder + L"\\" + name + L".bmp").c_str(), L"wb")) { DWORD size = (DWORD)px.size() * 4; BITMAPFILEHEADER h{0x4D42, 54 + size, 0, 0, 54}; fwrite(&h, 14, 1, f); fwrite(&b.bmiHeader, 40, 1, f); fwrite(px.data(), 4, px.size(), f); fclose(f); } }
    SelectObject(m, old); DeleteObject(bmp); DeleteDC(m); ReleaseDC(nullptr, s);
}
static bool is(double x, double y, DWORD want) { DWORD p = px[(int)(y * (high - 1)) * wide + (int)(x * (wide - 1))]; auto near1 = [&](int s) { return abs((int)(p >> s & 255) - (int)(want >> s & 255)) < 10; }; return near1(0) && near1(8) && near1(16); }
static bool four(double l, double t, double r, double b) { return is(l, t, 0xff0000) && is(r, t, 0x00ff00) && is(l, b, 0x0000ff) && is(r, b, 0xffffff); }
static int lit() { int n = 0; for (auto p : px) if ((p >> 8 & 255) > 100) n++; return n; }
// All of it on the screen: what hangs over the edge is not drawn and would come out black.
static void resize(int cx, int cy) { RECT r, c, d; SystemParametersInfoW(SPI_GETWORKAREA, 0, &d, 0); GetWindowRect(w, &r); GetClientRect(w, &c); SetWindowPos(w, nullptr, d.left + 40, d.top + 40, cx + (r.right - r.left - c.right), cy + (r.bottom - r.top - c.bottom), SWP_NOZORDER | SWP_NOACTIVATE); }
constexpr DWORD Dark = 0x0E1217;

int wmain(int n, wchar_t** a) {
    if (n < 2) return 2; if (n > 2) folder = a[2]; SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); winrt::handle other{OpenEventW(SYNCHRONIZE, FALSE, L"Global\\SeatViewReady")}; if (other) { puts("skipped: a seat is open and sends its picture"); return 0; }
    SECURITY_ATTRIBUTES sa{sizeof sa, nullptr, TRUE}; HANDLE from, to; CreatePipe(&from, &to, &sa, 0); STARTUPINFOW s{sizeof s}; s.dwFlags = STARTF_USESTDHANDLES; s.hStdOutput = to; PROCESS_INFORMATION p; std::wstring line = L"\"" + std::wstring(a[1]) + L"\" 13";
    if (!CreateProcessW(a[1], line.data(), nullptr, nullptr, TRUE, 0, nullptr, nullptr, &s, &p)) { puts("FAILED to start"); return 1; } CloseHandle(to);
    for (int i = 0; i < 50 && !w; i++) { Sleep(50); HWND f = FindWindowW(L"SeatLook", nullptr); DWORD pid = 0; if (f) GetWindowThreadProcessId(f, &pid); if (pid == p.dwProcessId) w = f; } if (!w) { puts("FAILED: no window"); return 1; }
    Sleep(500); shoot(L"1-waiting"); ok(is(0.05, 0.05, Dark) && lit() > 100, "before the picture it says that it waits");
    ULONGLONG t0 = GetTickCount64(); { Sender one(2560, 1440); one.run(1500); shoot(L"2-picture"); ok(four(0.02, 0.03, 0.98, 0.97), "the whole screen of the friend, colours in place"); ok(abs((double)wide / high - 16.0 / 9) < 0.02, "the window has the shape of his screen");
        resize(1200, 400); one.run(500); shoot(L"3-wide"); ok(is(0.02, 0.5, Dark) && is(0.98, 0.5, Dark) && four(0.23, 0.03, 0.77, 0.97), "in a wide window it is not stretched, bars at the sides");
        ShowWindow(w, SW_SHOWMINNOACTIVE); one.run(400); ShowWindow(w, SW_SHOWNOACTIVATE); one.run(400); shoot(L"4-back"); ok(four(0.23, 0.03, 0.77, 0.97), "after minimizing the picture is back"); }
    double sent = (GetTickCount64() - t0) / 1000.0; Sleep(2600); shoot(L"5-gone"); ok(is(0.23, 0.05, Dark) && is(0.77, 0.95, Dark) && lit() > 100, "the sender has gone: no frozen picture, the words are back");
    t0 = GetTickCount64(); { Sender two(1280, 1024); two.run(900); shoot(L"6-other"); ok(four(0.02, 0.03, 0.98, 0.97) && abs((double)wide / high - 1.25) < 0.02, "another sender with another shape is shown too"); } sent += (GetTickCount64() - t0) / 1000.0;
    WaitForSingleObject(p.hProcess, 15000); DWORD code = 99; GetExitCodeProcess(p.hProcess, &code); char text[80] = ""; DWORD got = 0; ReadFile(from, text, 79, &got, nullptr); long shown = 0; sscanf_s(text, "shown %ld", &shown); printf("     %ld pictures in %.1f s\n", shown, sent);
    ok(code == 0 && shown > 60 && shown < sent * 90, "it ends well and shows no more pictures than needed"); return bad;
}
