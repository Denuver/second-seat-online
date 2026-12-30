// The owner's window onto the friend's screen. Only looks: no click and no key goes back.
// The picture comes from "seatview send" in the friend's session as a texture both sides share, so it never leaves the graphics card.
// The service starts the sender when it sees this program running and ends it when the window is closed.
//   seatlook [seconds]      seconds is for the test: how long to run, then it says how many pictures were shown
#define NOMINMAX
#include <windows.h>
#include <d3d11_1.h>
#include <dwmapi.h>
#include <dxgi1_2.h>
#include <winrt/base.h>
#include <algorithm>
#include <cstdio>
#include <string>
using winrt::com_ptr;

constexpr auto Frame = L"Global\\SeatViewFrame", Ready = L"Global\\SeatViewReady", Renewed = L"Global\\SeatViewRenewed", Waiting = L"Жду картинку с экрана друга", Nothing = L"Картинки нет. Место для друга открыто?", Strange = L"Непонятная картинка", Title = L"Экран друга", Above = L"Поверх других окон";
constexpr DWORD Access = DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE; constexpr UINT OnTop = 0x1000, Largest = 8192; constexpr COLORREF Back = RGB(14, 18, 23), Text = RGB(147, 162, 178);
// English unless the owner has chosen Russian in the panel, see Lang.cs.
static const wchar_t* tell(const wchar_t* russian) {
    static const bool own = [] { wchar_t v[8] = L""; DWORD n = sizeof v; RegGetValueW(HKEY_CURRENT_USER, L"Software\\SecondSeat", L"Language", RRF_RT_REG_SZ, nullptr, v, &n); return !wcscmp(v, L"ru"); }(); if (own) return russian;
    static const wchar_t* const all[][2] = {{Waiting, L"Waiting for the friend's screen"}, {Nothing, L"No picture. Is the seat open for your friend?"}, {Strange, L"Unknown kind of picture"}, {Title, L"Friend's screen"}, {Above, L"Always on top"}}; for (auto& a : all) if (!wcscmp(a[0], russian)) return a[1]; return russian;
}
static double aspect = 16.0 / 9; static std::wstring words = tell(Waiting); static bool over = false, dirty = false;
static HWND screen = nullptr; // Holds the picture. A window that has shown pictures from the graphics card cannot be written on any more, so the words are in the window behind it.

static SIZE frameOf(HWND w) { RECT r{0, 0, 100, 100}; AdjustWindowRectExForDpi(&r, (DWORD)GetWindowLongPtrW(w, GWL_STYLE), FALSE, (DWORD)GetWindowLongPtrW(w, GWL_EXSTYLE), GetDpiForWindow(w)); return {r.right - r.left - 100, r.bottom - r.top - 100}; }

// The whole of the friend's screen in its own shape, whatever shape the window has.
static void fit(HWND w) {
    if (!screen) return; RECT r; GetClientRect(w, &r); int wide = r.right, high = r.bottom; if (wide <= 0 || high <= 0) return;
    if (wide > high * aspect) wide = std::max(1, (int)(high * aspect + 0.5)); else high = std::max(1, (int)(wide / aspect + 0.5));
    SetWindowPos(screen, nullptr, (r.right - wide) / 2, (r.bottom - high) / 2, wide, high, SWP_NOZORDER | SWP_NOACTIVATE);
}

static void paint(HWND w) {
    PAINTSTRUCT p; HDC dc = BeginPaint(w, &p); RECT r; GetClientRect(w, &r); auto back = CreateSolidBrush(Back); FillRect(dc, &r, back); DeleteObject(back);
    if (!screen) {
        auto font = CreateFontW(-MulDiv(12, GetDpiForWindow(w), 72), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI"); auto old = SelectObject(dc, font);
        SetBkMode(dc, TRANSPARENT); SetTextColor(dc, Text); DrawTextW(dc, words.c_str(), -1, &r, DT_CENTER | DT_VCENTER | DT_SINGLELINE); SelectObject(dc, old); DeleteObject(font);
    }
    EndPaint(w, &p);
}

static LRESULT CALLBACK proc(HWND w, UINT m, WPARAM a, LPARAM b) {
    switch (m) {
    case WM_DESTROY: over = true; return 0;
    case WM_SIZE: fit(w); dirty = true; return 0;
    case WM_ERASEBKGND: return 1;
    case WM_PAINT: paint(w); return 0;
    case WM_SIZING: { // the window keeps the shape of the friend's screen, so that there are no bars
        auto r = (RECT*)b; auto f = frameOf(w); LONG wide = std::max(200L, r->right - r->left - f.cx), high = std::max(112L, r->bottom - r->top - f.cy);
        if (a == WMSZ_TOP || a == WMSZ_BOTTOM) wide = (LONG)(high * aspect); else high = (LONG)(wide / aspect);
        if (a == WMSZ_LEFT || a == WMSZ_TOPLEFT || a == WMSZ_BOTTOMLEFT) r->left = r->right - wide - f.cx; else r->right = r->left + wide + f.cx;
        if (a == WMSZ_TOP || a == WMSZ_TOPLEFT || a == WMSZ_TOPRIGHT) r->top = r->bottom - high - f.cy; else r->bottom = r->top + high + f.cy;
        return TRUE; }
    case WM_SYSCOMMAND:
        if ((a & 0xfff0) != OnTop) break;
        { bool now = !(GetWindowLongPtrW(w, GWL_EXSTYLE) & WS_EX_TOPMOST); SetWindowPos(w, now ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); CheckMenuItem(GetSystemMenu(w, FALSE), OnTop, now ? MF_CHECKED : MF_UNCHECKED); }
        return 0;
    }
    return DefWindowProcW(w, m, a, b);
}

static void pump() { for (MSG m; PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE);) { TranslateMessage(&m); DispatchMessageW(&m); } }
static void rest(DWORD ms) { MsgWaitForMultipleObjects(0, nullptr, FALSE, ms, QS_ALLINPUT); pump(); }
static double nowMs() { static const double tick = [] { LARGE_INTEGER f; QueryPerformanceFrequency(&f); return 1000.0 / f.QuadPart; }(); LARGE_INTEGER n; QueryPerformanceCounter(&n); return n.QuadPart * tick; }

static void say(HWND w, const wchar_t* russian) { auto text = tell(russian); bool shown = screen != nullptr; if (screen) { DestroyWindow(screen); screen = nullptr; } if (shown || words != text) { words = text; InvalidateRect(w, nullptr, FALSE); } }

struct Shared { com_ptr<ID3D11Device> dev; com_ptr<ID3D11Texture2D> texture; };
static Shared open() {
    com_ptr<IDXGIFactory1> f; if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(f.put())))) return {}; com_ptr<IDXGIAdapter1> a;
    for (UINT i = 0; f->EnumAdapters1(i, a.put()) == S_OK; i++, a = nullptr) {
        Shared s; if (FAILED(D3D11CreateDevice(a.get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, s.dev.put(), nullptr, nullptr))) continue;
        if (auto d = s.dev.try_as<ID3D11Device1>()) if (SUCCEEDED(d->OpenSharedResourceByName(Frame, Access, IID_PPV_ARGS(s.texture.put())))) return s;
    }
    return {};
}

// Shows pictures until the sender starts over, goes away, or the window is closed.
static long show(HWND w, HINSTANCE me, Shared& s, D3D11_TEXTURE2D_DESC const& t, IDXGIKeyedMutex* key, HANDLE ready, HANDLE renewed, ULONGLONG end) {
    constexpr double Pace = 12; // his screen gives 60 pictures a second at most, more would only load the owner's graphics card
    aspect = (double)t.Width / t.Height;
    if (!IsZoomed(w) && !IsIconic(w)) { RECT now; GetWindowRect(w, &now); SendMessageW(w, WM_SIZING, WMSZ_BOTTOMRIGHT, (LPARAM)&now); SetWindowPos(w, nullptr, 0, 0, now.right - now.left, now.bottom - now.top, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE); }
    screen = CreateWindowExW(WS_EX_NOPARENTNOTIFY, L"SeatLookScreen", L"", WS_CHILD | WS_DISABLED, 0, 0, 16, 9, w, nullptr, me, nullptr); winrt::check_pointer(screen); fit(w);

    com_ptr<ID3D11DeviceContext> x; s.dev->GetImmediateContext(x.put()); com_ptr<IDXGIAdapter> a; winrt::check_hresult(s.dev.as<IDXGIDevice>()->GetAdapter(a.put())); com_ptr<IDXGIFactory2> f; winrt::check_hresult(a->GetParent(IID_PPV_ARGS(f.put())));
    DXGI_SWAP_CHAIN_DESC1 d{}; d.Width = t.Width; d.Height = t.Height; d.Format = t.Format; d.SampleDesc.Count = 1; d.BufferCount = 2; d.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT; d.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD; d.Scaling = DXGI_SCALING_STRETCH; // Windows itself fits it into the window
    com_ptr<IDXGISwapChain1> chain; winrt::check_hresult(f->CreateSwapChainForHwnd(s.dev.get(), screen, &d, nullptr, nullptr, chain.put())); f->MakeWindowAssociation(screen, DXGI_MWA_NO_ALT_ENTER); s.dev.as<IDXGIDevice1>()->SetMaximumFrameLatency(1);

    HANDLE wait[] = {renewed, ready}; double last = 0, alive = nowMs(); long shown = 0; dirty = true;
    while (!over && GetTickCount64() < end) {
        double since = nowMs() - last; DWORD what = MsgWaitForMultipleObjects(2, wait, FALSE, !dirty ? 250 : since < Pace ? (DWORD)(Pace - since) + 1 : 0, QS_ALLINPUT); pump();
        if (over || what == WAIT_OBJECT_0) break; if (what == WAIT_OBJECT_0 + 1) dirty = true;
        if (nowMs() - alive > 1500) { alive = nowMs(); com_ptr<ID3D11Texture2D> again; if (FAILED(s.dev.as<ID3D11Device1>()->OpenSharedResourceByName(Frame, Access, IID_PPV_ARGS(again.put())))) break; } // a still picture is fine, a sender that has gone is not
        if (IsIconic(w)) dirty = false; if (!dirty || nowMs() - last < Pace) continue;
        HRESULT got = key->AcquireSync(0, 8); if (got == WAIT_TIMEOUT) continue; if (got != S_OK) break;
        com_ptr<ID3D11Texture2D> back; HRESULT have = chain->GetBuffer(0, IID_PPV_ARGS(back.put())); if (SUCCEEDED(have)) x->CopyResource(back.get(), s.texture.get()); key->ReleaseSync(0); winrt::check_hresult(have);
        winrt::check_hresult(chain->Present(0, 0)); if (!shown++) ShowWindow(screen, SW_SHOWNA); last = nowMs(); dirty = false;
    }
    x->ClearState(); x->Flush(); return shown;
}

int WINAPI wWinMain(HINSTANCE me, HINSTANCE, PWSTR line, int) {
    int seconds = _wtoi(line); if (seconds <= 0) if (HWND other = FindWindowW(L"SeatLook", nullptr)) { if (IsIconic(other)) ShowWindow(other, SW_RESTORE); SetForegroundWindow(other); return 0; }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); ULONGLONG end = seconds > 0 ? GetTickCount64() + seconds * 1000ull : ~0ull; long shown = 0;
    WNDCLASSW c{}; c.lpfnWndProc = proc; c.lpszClassName = L"SeatLook"; c.hInstance = me; c.hCursor = LoadCursorW(nullptr, IDC_ARROW); c.hIcon = LoadIconW(me, MAKEINTRESOURCEW(1)); c.style = CS_HREDRAW | CS_VREDRAW; RegisterClassW(&c);
    WNDCLASSW k{}; k.lpfnWndProc = DefWindowProcW; k.lpszClassName = L"SeatLookScreen"; k.hInstance = me; RegisterClassW(&k);
    UINT dpi = GetDpiForSystem(); RECT desk; SystemParametersInfoW(SPI_GETWORKAREA, 0, &desk, 0); RECT r{0, 0, MulDiv(800, dpi, 96), MulDiv(450, dpi, 96)}; constexpr DWORD Style = WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN; AdjustWindowRectExForDpi(&r, Style, FALSE, 0, dpi);
    HWND w = CreateWindowExW(0, L"SeatLook", tell(Title), Style, desk.right - (r.right - r.left) - 24, desk.bottom - (r.bottom - r.top) - 24, r.right - r.left, r.bottom - r.top, nullptr, nullptr, me, nullptr); if (!w) return 1;
    BOOL dark = TRUE; COLORREF bar = Back; DwmSetWindowAttribute(w, 20, &dark, sizeof dark); DwmSetWindowAttribute(w, 35, &bar, sizeof bar);
    auto menu = GetSystemMenu(w, FALSE); AppendMenuW(menu, MF_SEPARATOR, 0, nullptr); AppendMenuW(menu, MF_STRING, OnTop, tell(Above)); ShowWindow(w, seconds > 0 ? SW_SHOWNOACTIVATE : SW_SHOW);

    winrt::handle ready, renewed; ULONGLONG since = GetTickCount64();
    while (!over && GetTickCount64() < end) try {
        // The events belong to the sender. While it is not there, there is nothing to wait for.
        if (!ready) ready.attach(OpenEventW(SYNCHRONIZE | EVENT_MODIFY_STATE, FALSE, Ready)); if (!renewed) renewed.attach(OpenEventW(SYNCHRONIZE, FALSE, Renewed)); auto s = ready && renewed ? open() : Shared{};
        if (!s.texture) { say(w, GetTickCount64() - since > 10000 ? Nothing : Waiting); rest(150); continue; }
        D3D11_TEXTURE2D_DESC t{}; s.texture->GetDesc(&t); auto key = s.texture.try_as<IDXGIKeyedMutex>();
        if (!key || !t.Width || !t.Height || t.Width > Largest || t.Height > Largest || t.Format != DXGI_FORMAT_B8G8R8A8_UNORM) { say(w, Strange); rest(500); continue; }
        shown += show(w, me, s, t, key.get(), ready.get(), renewed.get(), end); ready.close(); renewed.close(); since = GetTickCount64(); if (!over) say(w, Waiting);
    } catch (winrt::hresult_error const&) { say(w, Waiting); rest(300); }
    if (seconds > 0) { AttachConsole(ATTACH_PARENT_PROCESS); char text[80]; int n = sprintf_s(text, "shown %ld\n", shown); DWORD done; WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), text, n, &done, nullptr); }
    return 0;
}
