// LoveWMC external chart loader.
//
// Strategy:
//   1. At DLL load, wait for GameAssembly.dll and patch two fixed managed
//      entry points (RVAs are validated by their prologue bytes):
//        UnityEngine.Resources.Load(string, Type)
//        UnityEngine.TextAsset.get_text()
//      No il2cpp API is touched at this stage, so startup timing cannot crash
//      the runtime.
//   2. On the first intercepted call the module initialises itself (resolve
//      il2cpp classes, load the donor TextAsset, scan Mods/LoveWMC, merge the
//      song table). By then the runtime is fully live.
//
// Patches are plain 5-byte jumps into nearby relays; the displaced bytes are
// restored around pass-through calls, so no instruction relocation is needed.
#include <windows.h>
#include <string>
#include <vector>
#include <unordered_map>
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstdarg>
#include <process.h>

// ---------------- il2cpp ABI ----------------
struct Il2CppString { void* klass; void* monitor; int32_t length; char16_t chars[1]; };

typedef void* (*fn_domain_get)();
typedef void* (*fn_thread_attach)(void*);
typedef void* (*fn_domain_assembly_open)(void*, const char*);
typedef void* (*fn_assembly_get_image)(void*);
typedef void* (*fn_class_from_name)(void*, const char*, const char*);
typedef void* (*fn_class_get_method_from_name)(void*, const char*, int);
typedef void* (*fn_class_get_type)(void*);
typedef void* (*fn_type_get_object)(void*);
typedef void* (*fn_string_new_utf16)(const char16_t*, int32_t);
typedef void* (*fn_object_new)(void*);
typedef uint32_t (*fn_gchandle_new)(void*, int);
typedef void* (*fn_runtime_invoke)(void*, void*, void**, void**);
typedef void* (*fn_array_new)(void*, size_t);
typedef void* (*fn_object_unbox)(void*);
typedef void* (*fn_class_get_type_)(void*);

static fn_domain_get p_domain_get;
static fn_thread_attach p_thread_attach;
static fn_domain_assembly_open p_domain_assembly_open;
static fn_assembly_get_image p_assembly_get_image;
static fn_class_from_name p_class_from_name;
static fn_class_get_method_from_name p_class_get_method_from_name;
static fn_class_get_type p_class_get_type;
static fn_type_get_object p_type_get_object;
static fn_string_new_utf16 p_string_new_utf16;
static fn_object_new p_object_new;
static fn_gchandle_new p_gchandle_new;
static fn_runtime_invoke p_runtime_invoke;
static fn_array_new p_array_new;
static fn_object_unbox p_object_unbox;

static HMODULE g_gameassembly;
static HANDLE g_thread = nullptr;
static volatile LONG g_stop = 0;
static void* g_textasset_class;
static void* g_texasset_get_text_mi;
static void* g_resources_load_mi;
static void* g_donor_cached_ptr;
static void* g_type_textasset_obj;

static std::string g_logPath;
static void Log(const char* fmt, ...) {
    if (g_logPath.empty()) return;
    char buf[2048];
    va_list ap; va_start(ap, fmt);
    int n = vsnprintf(buf, sizeof(buf) - 1, fmt, ap);
    va_end(ap);
    if (n < 0) return;
    if (n > (int)sizeof(buf) - 2) n = (int)sizeof(buf) - 2;
    buf[n++] = 0x0A;
    HANDLE f = CreateFileA(g_logPath.c_str(), FILE_APPEND_DATA,
                           FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                           OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    DWORD w;
    WriteFile(f, buf, (DWORD)n, &w, nullptr);
    CloseHandle(f);
}

// ---------------- patch engine ----------------
enum HookId {
    HOOK_LOAD = 0, HOOK_GETTEXT = 1,
    HOOK_PLAY_SCHED = 2, HOOK_PLAY_DATA_SCHED = 3,
    HOOK_STARTTIME = 4, HOOK_STOP = 5, HOOK_PAUSE = 6, HOOK_SEEK = 7,
    HOOK_DSP = 8, HOOK_BGMLEN = 9, HOOK_PLAYDATA = 10, HOOK_VIS = 11, HOOK_PLAYING = 12, HOOK_RGM = 13
};

struct PatchSite {
    void* target = nullptr;
    uint8_t orig[5] = {};
    void* relay = nullptr;
};

static PatchSite g_loadSite;
static PatchSite g_textSite;
static CRITICAL_SECTION g_cs;

static void WriteJump(void* from, void* to) {
    uint8_t* p = (uint8_t*)from;
    DWORD old;
    VirtualProtect(p, 5, PAGE_EXECUTE_READWRITE, &old);
    p[0] = 0xE9;
    int32_t rel = (int32_t)((uintptr_t)to - ((uintptr_t)from + 5));
    memcpy(p + 1, &rel, 4);
    VirtualProtect(p, 5, old, &old);
    FlushInstructionCache(GetCurrentProcess(), p, 5);
}
static void PatchTarget(PatchSite& s) { WriteJump(s.target, s.relay); }
static void UnpatchTarget(PatchSite& s) {
    DWORD old;
    VirtualProtect(s.target, 5, PAGE_EXECUTE_READWRITE, &old);
    memcpy(s.target, s.orig, 5);
    VirtualProtect(s.target, 5, old, &old);
    FlushInstructionCache(GetCurrentProcess(), s.target, 5);
}

// Near relay: saves volatile integer registers, calls the dispatcher, returns
// the dispatcher's value straight to the original caller.
static void* BuildRelay(void* detourFn, int id, void* nearHint) {
    static const uint8_t prefix[] = {
        0x9C, 0x50, 0x51, 0x52,             // pushfq / push rax / rcx / rdx
        0x41, 0x50, 0x41, 0x51,             // push r8 / r9
        0x41, 0x52, 0x41, 0x53,             // push r10 / r11
        0x48, 0x89, 0xE1,                   // mov rcx, rsp
        0xBA, 0, 0, 0, 0,                   // mov edx, id  (imm32 at 16)
    };
    static const uint8_t mid[] = {
        0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, // mov rax, detourFn
        0x48, 0x83, 0xEC, 0x28,             // sub rsp, 0x28 (align + shadow)
        0xFF, 0xD0,                         // call rax
        0x48, 0x83, 0xC4, 0x28,             // add rsp, 0x28
        0x41, 0x5B, 0x41, 0x5A, 0x41, 0x59, 0x41, 0x58, // pop r11..r8
        0x5A, 0x59,                         // pop rdx / rcx
        0x48, 0x83, 0xC4, 0x08,             // add rsp, 8 (saved rax)
        0x9D, 0xC3,                         // popfq / ret
    };
    const size_t prefixLen = sizeof(prefix);
    const size_t total = prefixLen + sizeof(mid);
    uintptr_t t = (uintptr_t)nearHint;
    void* mem = nullptr;
    for (int i = 1; i < 8192 && !mem; ++i) {
        uintptr_t delta = (uintptr_t)i * 0x10000ull;
        uintptr_t candidates[2] = { t + delta, (t > delta ? t - delta : 0) };
        for (uintptr_t c : candidates) {
            if (!c) continue;
            void* p = VirtualAlloc((void*)(c & ~0xFFFull), total, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
            if (!p) continue;
            int64_t d = (int64_t)((uintptr_t)p - (t + 5));
            if (d >= INT32_MIN && d <= INT32_MAX) { mem = p; break; }
            VirtualFree(p, 0, MEM_RELEASE);
        }
    }
    if (!mem) return nullptr;
    uint8_t code[96];
    memcpy(code, prefix, prefixLen);
    int32_t hookId = id;
    memcpy(code + 16, &hookId, 4);
    memcpy(code + prefixLen, mid, sizeof(mid));
    uint64_t fn = (uint64_t)(uintptr_t)detourFn;
    memcpy(code + prefixLen + 2, &fn, 8);
    memcpy(mem, code, total);
    FlushInstructionCache(GetCurrentProcess(), mem, total);
    return mem;
}

// ---------------- mod data ----------------
struct Entry {
    std::string key;
    std::wstring file;
    void* fake = nullptr;
    void* text = nullptr;
};
static std::unordered_map<std::string, Entry*> g_entries;
static std::unordered_map<void*, Entry*> g_fake_map;
static std::unordered_map<void*, void*> g_real_text_map;

struct Cover {
    std::wstring file;
    void* sprite = nullptr;
    void* tex = nullptr;
};
static std::unordered_map<std::string, Cover*> g_covers;
static void* g_byte_class = nullptr;
static void* g_tex2d_class = nullptr;
static void* g_tex_base_class = nullptr;
static void* g_sprite_class = nullptr;
static void* m_tex_ctor2 = nullptr;
static void* m_loadimage = nullptr;
static void* m_sprite_create3 = nullptr;
static void* m_tex_getw = nullptr;
static void* m_tex_geth = nullptr;
static void* m_obj_alive = nullptr;

// ---- custom audio state
struct AudioSong {
    std::wstring file;
    void* clip = nullptr;
};
static std::unordered_map<std::string, AudioSong*> g_audio;   // folder(lower) -> wav
static std::string g_currentFolder;                            // set when a chart is served
static bool g_customActive = false;
static double g_customStartDsp = 0.0;
static float g_customLength = 0.0f;
static void* g_audioSource = nullptr;
static void* g_audioGameObject = nullptr;

static void* g_audioSettingsClass = nullptr;
static void* g_audioClipClass = nullptr;
static void* g_audioSourceClass = nullptr;
static void* g_gameObjectClass = nullptr;
static void* g_floatClass = nullptr;
static void* m_dsp_time = nullptr;
static void* m_audio_dsptime = nullptr;
static void* m_clip_create = nullptr;
static void* m_clip_setdata = nullptr;
static void* m_clip_getlength = nullptr;
static void* m_go_ctor = nullptr;
static void* m_go_addcomponent = nullptr;
static void* m_dontdestroy = nullptr;
static void* m_src_setclip = nullptr;
static void* m_src_playsched = nullptr;
static void* m_src_stop = nullptr;
static void* m_src_pause = nullptr;
static void* m_src_unpause = nullptr;
static void* m_src_setvolume = nullptr;

static PatchSite g_dspSite, g_startSite, g_lenSite, g_playSchedSite, g_playDataSchedSite,
                 g_stopSite, g_pauseSite, g_seekSite, g_playDataBgmSite, g_playBgmSite, g_playingSite, g_rgmSite;
static bool g_autoEnabled = false;
static bool g_autoChecked = false;
static int g_autoTick = 0;
static int g_autoLast = -1;
static void* g_mi_stop = nullptr;
static void* g_table_fake = nullptr;
static void* g_table_text = nullptr;
static volatile LONG g_initialized = 0;
static volatile LONG g_initializing = 0;

// ---------------- helpers ----------------
static std::wstring ExeDir() {
    wchar_t buf[MAX_PATH]{};
    GetModuleFileNameW(nullptr, buf, MAX_PATH);
    std::wstring s(buf);
    auto p = s.find_last_of(L"\\/");
    return p == std::wstring::npos ? s : s.substr(0, p);
}
static std::wstring Widen(const std::string& s) {
    if (s.empty()) return std::wstring();
    int n = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), nullptr, 0);
    std::wstring out((size_t)n, (wchar_t)0);
    MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), &out[0], n);
    return out;
}

static std::string Narrow(const std::wstring& w) {
    std::string s;
    for (wchar_t c : w) s.push_back((char)c);
    return s;
}
static std::string LowerAscii(std::string s) {
    for (auto& c : s) if (c >= 'A' && c <= 'Z') c += 32;
    return s;
}
static bool ReadFileBytes(const std::wstring& path, std::string& out) {
    HANDLE f = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER sz{};
    if (!GetFileSizeEx(f, &sz)) { CloseHandle(f); return false; }
    out.resize((size_t)sz.QuadPart);
    DWORD got = 0;
    bool ok = ReadFile(f, out.data(), (DWORD)out.size(), &got, nullptr) != 0;
    CloseHandle(f);
    if (!ok) return false;
    out.resize(got);
    if (out.size() >= 3 && (unsigned char)out[0] == 0xEF && (unsigned char)out[1] == 0xBB && (unsigned char)out[2] == 0xBF)
        out.erase(0, 3);
    return true;
}

static void* MakeFake() {
    void* obj = p_object_new(g_textasset_class);
    if (!obj) return nullptr;
    *(void**)((uint8_t*)obj + 0x10) = g_donor_cached_ptr;
    p_gchandle_new(obj, 0);
    return obj;
}
static void* MakeString(const std::string& utf8) {
    int n = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), nullptr, 0);
    if (n < 0) n = 0;
    std::vector<wchar_t> w((size_t)n + 1, 0);
    if (n > 0) MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), w.data(), n);
    void* s = p_string_new_utf16((const char16_t*)w.data(), n);
    if (s) p_gchandle_new(s, 0);
    return s;
}
static std::string Il2CppStringToUtf8(Il2CppString* s) {
    if (!s || s->length <= 0) return {};
    int n = WideCharToMultiByte(CP_UTF8, 0, (const wchar_t*)s->chars, s->length, nullptr, 0, nullptr, nullptr);
    std::string out((size_t)n, 0);
    if (n > 0) WideCharToMultiByte(CP_UTF8, 0, (const wchar_t*)s->chars, s->length, out.data(), n, nullptr, nullptr);
    return out;
}
static std::string Il2CppStringToAsciiLower(Il2CppString* s) {
    std::string out;
    if (!s) return out;
    out.reserve((size_t)s->length);
    for (int i = 0; i < s->length; ++i) {
        char16_t c = s->chars[i];
        char ch = (c < 128) ? (char)c : '?';
        if (ch >= 'A' && ch <= 'Z') ch += 32;
        out.push_back(ch);
    }
    return out;
}

// ---------------- managed calls ----------------
static void* RawResourcesLoad(const std::string& path) {
    void* pathStr = MakeString(path);
    if (!pathStr) return nullptr;
    void* args[2] = { pathStr, g_type_textasset_obj };
    void* exc = nullptr;
    void* obj = p_runtime_invoke(g_resources_load_mi, nullptr, args, &exc);
    if (exc) return nullptr;
    return obj;
}
static std::string RawGetText(void* textasset) {
    if (!textasset) return {};
    void* exc = nullptr;
    void* s = p_runtime_invoke(g_texasset_get_text_mi, textasset, nullptr, &exc);
    if (exc || !s) return {};
    return Il2CppStringToUtf8((Il2CppString*)s);
}

// ---------------- il2cpp bootstrap ----------------
static bool ResolveIl2cpp() {
    g_gameassembly = GetModuleHandleA("GameAssembly.dll");
    if (!g_gameassembly) return false;
    auto get = [](const char* n) { return (void*)GetProcAddress(g_gameassembly, n); };
    p_domain_get = (fn_domain_get)get("il2cpp_domain_get");
    p_thread_attach = (fn_thread_attach)get("il2cpp_thread_attach");
    p_domain_assembly_open = (fn_domain_assembly_open)get("il2cpp_domain_assembly_open");
    p_assembly_get_image = (fn_assembly_get_image)get("il2cpp_assembly_get_image");
    p_class_from_name = (fn_class_from_name)get("il2cpp_class_from_name");
    p_class_get_method_from_name = (fn_class_get_method_from_name)get("il2cpp_class_get_method_from_name");
    p_class_get_type = (fn_class_get_type)get("il2cpp_class_get_type");
    p_type_get_object = (fn_type_get_object)get("il2cpp_type_get_object");
    p_string_new_utf16 = (fn_string_new_utf16)get("il2cpp_string_new_utf16");
    p_object_new = (fn_object_new)get("il2cpp_object_new");
    p_gchandle_new = (fn_gchandle_new)get("il2cpp_gchandle_new");
    p_runtime_invoke = (fn_runtime_invoke)get("il2cpp_runtime_invoke");
    p_array_new = (fn_array_new)get("il2cpp_array_new");
    p_object_unbox = (fn_object_unbox)get("il2cpp_object_unbox");
    return p_domain_get && p_thread_attach && p_domain_assembly_open && p_assembly_get_image &&
           p_class_from_name && p_class_get_method_from_name && p_type_get_object &&
           p_string_new_utf16 && p_object_new && p_gchandle_new && p_runtime_invoke &&
           p_array_new && p_object_unbox;
}
static void* GetImage(const char* asmName) {
    void* domain = p_domain_get();
    if (!domain) return nullptr;
    p_thread_attach(domain);
    void* asm_ = p_domain_assembly_open(domain, asmName);
    if (!asm_) return nullptr;
    return p_assembly_get_image(asm_);
}

struct ModSong { std::wstring folder; std::wstring dir; std::wstring cover; std::wstring audio; };

static void ScanMods(std::vector<ModSong>& songs) {
    std::wstring root = ExeDir() + L"/Mods/LoveWMC/songs";
    WIN32_FIND_DATAW fd{};
    HANDLE h = FindFirstFileW((root + L"\\*").c_str(), &fd);
    if (h == INVALID_HANDLE_VALUE) return;
    do {
        if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) continue;
        if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) continue;
        ModSong s;
        s.folder = fd.cFileName;
        s.dir = root + L"/" + fd.cFileName;
        const wchar_t* coverNames[] = { L"bg.png", L"bg.jpg", L"cover.png", L"cover.jpg" };
        for (auto* cn : coverNames) {
            std::wstring cand = s.dir + L"/" + cn;
            DWORD attr = GetFileAttributesW(cand.c_str());
            if (attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY)) {
                s.cover = cand;
                break;
            }
        }
        {
            const wchar_t* audioNames[] = { L"audio.wav", L"audio.mp3", L"audio.ogg", L"audio.flac" };
            for (auto* an : audioNames) {
                std::wstring cand = s.dir + L"/" + an;
                DWORD attr = GetFileAttributesW(cand.c_str());
                if (attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY)) { s.audio = cand; break; }
            }
        }
        songs.push_back(s);
    } while (FindNextFileW(h, &fd));
    FindClose(h);
}

static void BuildEntries(const std::vector<ModSong>& songs) {
    for (const auto& song : songs) {
        std::string folder = Narrow(song.folder);
        for (int i = 1; i <= 10; ++i) {
            wchar_t name[32];
            swprintf_s(name, L"data_%02d.txt", i);
            std::wstring file = song.dir + L"/" + name;
            std::string content;
            if (!ReadFileBytes(file, content) || content.empty()) continue;
            Entry* e = new Entry();
            e->file = file;
            char keybuf[128];
            sprintf_s(keybuf, "musicgame/%s/data_%02d", folder.c_str(), i);
            e->key = LowerAscii(keybuf);
            e->text = MakeString(content);
            e->fake = MakeFake();
            if (!e->text || !e->fake) { delete e; continue; }
            g_entries[e->key] = e;
            g_fake_map[e->fake] = e;
            Log("chart %s (%zu bytes)", e->key.c_str(), content.size());
        }
    }
}

static int BoxedInt(void* method, void* obj) {
    void* exc = nullptr;
    void* r = p_runtime_invoke(method, obj, nullptr, &exc);
    if (exc || !r) return 0;
    int* v = (int*)p_object_unbox(r);
    return v ? *v : 0;
}

static bool ObjectAlive(void* obj) {
    if (!obj) return false;
    if (!m_obj_alive) return true;
    void* exc = nullptr;
    void* r = p_runtime_invoke(m_obj_alive, nullptr, &obj, &exc);
    if (exc || !r) return false;
    uint8_t* b = (uint8_t*)p_object_unbox(r);
    return b ? (*b != 0) : false;
}

static void* BuildCover(const std::wstring& file) {
    (void)file; return nullptr;
}

static void* BuildSpriteFromTex(Cover* c) {
    if (!c || !c->tex) return nullptr;
    int tw = BoxedInt(m_tex_getw, c->tex);
    int th = BoxedInt(m_tex_geth, c->tex);
    if (tw <= 0 || th <= 0) return nullptr;
    struct RectF2 { float x, y, w, h; } rect = { 0.f, 0.f, (float)tw, (float)th };
    struct Vec2F2 { float x, y; } pivot = { 0.5f, 0.5f };
    void* sargs[3] = { c->tex, &rect, &pivot };
    void* exc = nullptr;
    void* sprite = p_runtime_invoke(m_sprite_create3, nullptr, sargs, &exc);
    if (exc || !sprite) return nullptr;
    if (p_gchandle_new) p_gchandle_new(sprite, 0);
    c->sprite = sprite;
    return sprite;
}

static void* BuildTextureFor(Cover* c) {
    std::wstring file = c->file;
    std::string bytes;
    if (!ReadFileBytes(file, bytes) || bytes.empty()) { Log("cover: cannot read file"); return nullptr; }
    void* arr = p_array_new(g_byte_class, bytes.size());
    if (!arr) { Log("cover: array alloc failed"); return nullptr; }
    memcpy((uint8_t*)arr + 0x20, bytes.data(), bytes.size());
    void* tex = p_object_new(g_tex2d_class);
    if (!tex) return nullptr;
    int w = 2, h = 2;
    void* cargs[2] = { &w, &h };
    void* exc = nullptr;
    p_runtime_invoke(m_tex_ctor2, tex, cargs, &exc);
    if (exc) { Log("cover: Texture2D ctor failed"); return nullptr; }
    uint8_t mark = 0;
    void* largs[3] = { tex, arr, &mark };
    p_runtime_invoke(m_loadimage, nullptr, largs, &exc);
    if (exc) { Log("cover: LoadImage failed"); return nullptr; }
    int tw = BoxedInt(m_tex_getw, tex);
    int th = BoxedInt(m_tex_geth, tex);
    if (tw <= 0 || th <= 0) { Log("cover: bad size %dx%d", tw, th); return nullptr; }
    if (p_gchandle_new) p_gchandle_new(tex, 0);
    c->tex = tex;
    Log("cover: texture %dx%d %p for %s", tw, th, tex, Narrow(file).c_str());
    return tex;
}

static void BuildAudioSongs(const std::vector<ModSong>& songs) {
    for (const auto& s : songs) {
        if (s.audio.empty()) continue;
        AudioSong* a = new AudioSong();
        a->file = s.audio;
        g_audio[LowerAscii(Narrow(s.folder))] = a;
        Log("audio: registered %ls", s.audio.c_str());
    }
}

static void BuildCovers(const std::vector<ModSong>& songs) {
    for (const auto& s : songs) {
        if (s.cover.empty()) continue;
        Cover* c = new Cover();
        c->file = s.cover;
        char keybuf[160];
        sprintf_s(keybuf, "musicgame/%s/bg", Narrow(s.folder).c_str());
        g_covers[LowerAscii(keybuf)] = c;
        Log("cover: registered %s -> %ls", keybuf, s.cover.c_str());
    }
}

static bool TextLooksLikeTable(void* strObj) {
    if (!strObj) return false;
    int len = *(int*)((uint8_t*)strObj + 0x10);
    if (len < 9) return false;
    const wchar_t* p = (const wchar_t*)((uint8_t*)strObj + 0x14);
    // "Id	Lock	music	Hidden	Tips"
    return p[0] == L'I' && p[1] == L'd' && p[2] == L'	' && p[3] == L'L' && p[4] == L'o' &&
           p[5] == L'c' && p[6] == L'k' && p[7] == L'	';
}

static void BuildTable(const std::vector<ModSong>& songs) {
    void* realTable = RawResourcesLoad("RhyhmMusic");
    std::string base = RawGetText(realTable);
    std::string out = base;
    if (!out.empty() && out.back() != '\n') out += "\r\n";
    int id = 1000;
    for (const auto& s : songs) {
        char row[512];
        sprintf_s(row, "%d\t\t%s\t\t\t\r\n", id++, Narrow(s.folder).c_str());
        out += row;
    }
    g_table_text = MakeString(out);
    g_table_fake = MakeFake();
    if (realTable && g_table_text) g_real_text_map[realTable] = g_table_text;
    Log("table %zu bytes, %zu songs (real object %p)", out.size(), songs.size(), realTable);
}

static void StartPrefetch();
static void ResolveAudioApis();
static void InstallAudioHooks();

static bool InitializeMod() {
    if (!ResolveIl2cpp()) { Log("init: il2cpp exports missing"); return false; }
    void* domain = p_domain_get();
    if (!domain) { Log("init: no domain"); return false; }
    p_thread_attach(domain);

    void* coreImg = GetImage("UnityEngine.CoreModule.dll");
    if (!coreImg) { Log("init: no CoreModule image"); return false; }
    g_textasset_class = p_class_from_name(coreImg, "UnityEngine", "TextAsset");
    void* resourcesClass = p_class_from_name(coreImg, "UnityEngine", "Resources");
    if (!g_textasset_class || !resourcesClass) { Log("init: engine classes missing"); return false; }

    g_texasset_get_text_mi = p_class_get_method_from_name(g_textasset_class, "get_text", 0);
    g_resources_load_mi = p_class_get_method_from_name(resourcesClass, "Load", 2);
    if (!g_texasset_get_text_mi || !g_resources_load_mi) { Log("init: methods missing"); return false; }
    g_type_textasset_obj = p_type_get_object(p_class_get_type(g_textasset_class));

    g_byte_class = p_class_from_name(GetImage("mscorlib.dll"), "System", "Byte");
    g_tex2d_class = p_class_from_name(coreImg, "UnityEngine", "Texture2D");
    g_tex_base_class = p_class_from_name(coreImg, "UnityEngine", "Texture");
    g_sprite_class = p_class_from_name(coreImg, "UnityEngine", "Sprite");
    void* imgConvImg = GetImage("UnityEngine.ImageConversionModule.dll");
    void* imgConv = imgConvImg ? p_class_from_name(imgConvImg, "UnityEngine", "ImageConversion") : nullptr;
    if (g_byte_class && g_tex2d_class && g_tex_base_class && g_sprite_class && imgConv) {
        m_tex_ctor2 = p_class_get_method_from_name(g_tex2d_class, ".ctor", 2);
        m_loadimage = p_class_get_method_from_name(imgConv, "LoadImage", 3);
        m_sprite_create3 = p_class_get_method_from_name(g_sprite_class, "Create", 3);
        m_tex_getw = p_class_get_method_from_name(g_tex_base_class, "get_width", 0);
        m_tex_geth = p_class_get_method_from_name(g_tex_base_class, "get_height", 0);
    }
    Log("cover apis: %p %p %p %p %p", m_tex_ctor2, m_loadimage, m_sprite_create3, m_tex_getw, m_tex_geth);

    ResolveAudioApis();


    void* donor = nullptr;
    const char* donors[] = { "MusicGame/song_01/data_01", "musicgame/song_01/data_01",
                             "MusicGame/song_test/data_01", "MusicGame/song_02/data_01" };
    for (auto* d : donors) {
        donor = RawResourcesLoad(d);
        if (donor) { Log("init: donor %s", d); break; }
    }
    if (!donor) { Log("init: no donor TextAsset"); return false; }
    g_donor_cached_ptr = *(void**)((uint8_t*)donor + 0x10);

    std::vector<ModSong> songs;
    ScanMods(songs);
    Log("init: %zu mod songs", songs.size());
    BuildEntries(songs);
    BuildCovers(songs);
    BuildAudioSongs(songs);
    BuildTable(songs);
    InstallAudioHooks();
    Log("init: complete");
    return true;
}


// ---------------- custom audio (native FMOD core) ----------------
// The managed AudioClip.Create/PlayScheduled/AudioSettings.dspTime APIs were
// stripped from this build, so playback goes through the FMOD 5 core API that
// fmodstudio.dll exports. The game's own clock is FMOD's DSP clock, so a
// channel scheduled on that clock stays in sync with the chart.
typedef int (*pfn_sys_get_format)(void*, int*, int*, int*);
typedef int (*pfn_sys_get_master)(void*, void**);
typedef int (*pfn_group_clock)(void*, unsigned long long*, unsigned long long*);
typedef int (*pfn_sys_create_sound)(void*, const char*, unsigned int, void*, void**);
typedef int (*pfn_sound_get_length)(void*, unsigned int*, unsigned int);
typedef int (*pfn_sys_play_sound)(void*, void*, void*, int, void**);
typedef int (*pfn_channel_set_delay)(void*, unsigned long long, unsigned long long, int);
typedef int (*pfn_channel_set_paused)(void*, int);
typedef int (*pfn_channel_stop)(void*);
typedef int (*pfn_sound_release)(void*);
typedef int (*pfn_channel_is_playing)(void*, int*);
typedef int (*pfn_channel_set_position)(void*, unsigned int, unsigned int);
typedef int (*pfn_studio_event_stop)(void*, int);
typedef int (*pfn_sys_create_dsp)(void*, int, void**);
typedef int (*pfn_dsp_set_int)(void*, int, int);
typedef int (*pfn_dsp_set_active)(void*, int);
typedef int (*pfn_channel_add_dsp)(void*, int, void*);
typedef int (*pfn_dsp_get_param)(void*, int, void**, unsigned int*, int*, int);
typedef int (*pfn_dsp_release)(void*);

static pfn_sys_get_format p_get_format = nullptr;
static pfn_sys_get_master p_get_master = nullptr;
static pfn_group_clock p_group_clock = nullptr;
static pfn_sys_create_sound p_create_sound = nullptr;
static pfn_sound_get_length p_sound_length = nullptr;
static pfn_sys_play_sound p_play_sound = nullptr;
static pfn_channel_set_delay p_set_delay = nullptr;
static pfn_channel_set_paused p_set_paused = nullptr;
static pfn_channel_stop p_channel_stop = nullptr;
static pfn_sound_release p_sound_release = nullptr;
static pfn_channel_is_playing p_channel_playing = nullptr;
static pfn_channel_set_position p_channel_setpos = nullptr;
static pfn_studio_event_stop p_studio_stop = nullptr;
static pfn_sys_create_dsp p_create_dsp = nullptr;
static pfn_dsp_set_int p_dsp_set_int = nullptr;
static pfn_dsp_set_active p_dsp_set_active = nullptr;
static pfn_channel_add_dsp p_channel_add_dsp = nullptr;
static pfn_dsp_get_param p_dsp_get_param = nullptr;
static pfn_dsp_release p_dsp_release = nullptr;
static void* g_fftDsp = nullptr;
static void* g_fftArr = nullptr;
static void* g_intptrClass = nullptr;
static PatchSite g_visSite;

static void* g_fmodSystem = nullptr;
static std::unordered_map<std::string, void*> g_soundCache;
static void* g_customSound = nullptr;
static void* g_customChannel = nullptr;
static const double kAudioLead = 0.35;

static void* ResolveFmodExport(const char* name) {
    HMODULE m = GetModuleHandleA("fmodstudio.dll");
    if (!m) m = LoadLibraryA("fmodstudio.dll");
    if (!m) return nullptr;
    return (void*)GetProcAddress(m, name);
}

static void ResolveFmodApis() {
    if (g_fmodSystem && p_create_sound) return;
    p_get_format = (pfn_sys_get_format)ResolveFmodExport("FMOD5_System_GetSoftwareFormat");
    p_get_master = (pfn_sys_get_master)ResolveFmodExport("FMOD5_System_GetMasterChannelGroup");
    p_group_clock = (pfn_group_clock)ResolveFmodExport("FMOD5_ChannelGroup_GetDSPClock");
    p_create_sound = (pfn_sys_create_sound)ResolveFmodExport("FMOD5_System_CreateSound");
    p_sound_length = (pfn_sound_get_length)ResolveFmodExport("FMOD5_Sound_GetLength");
    p_play_sound = (pfn_sys_play_sound)ResolveFmodExport("FMOD5_System_PlaySound");
    p_set_delay = (pfn_channel_set_delay)ResolveFmodExport("FMOD5_Channel_SetDelay");
    p_set_paused = (pfn_channel_set_paused)ResolveFmodExport("FMOD5_Channel_SetPaused");
    p_channel_stop = (pfn_channel_stop)ResolveFmodExport("FMOD5_Channel_Stop");
    p_sound_release = (pfn_sound_release)ResolveFmodExport("FMOD5_Sound_Release");
    p_channel_playing = (pfn_channel_is_playing)ResolveFmodExport("FMOD5_Channel_IsPlaying");
    p_channel_setpos = (pfn_channel_set_position)ResolveFmodExport("FMOD5_Channel_SetPosition");
    p_studio_stop = (pfn_studio_event_stop)ResolveFmodExport("FMOD_Studio_EventInstance_Stop");
    p_create_dsp = (pfn_sys_create_dsp)ResolveFmodExport("FMOD5_System_CreateDSPByType");
    p_dsp_set_int = (pfn_dsp_set_int)ResolveFmodExport("FMOD5_DSP_SetParameterInt");
    p_dsp_set_active = (pfn_dsp_set_active)ResolveFmodExport("FMOD5_DSP_SetActive");
    p_channel_add_dsp = (pfn_channel_add_dsp)ResolveFmodExport("FMOD5_Channel_AddDSP");
    p_dsp_get_param = (pfn_dsp_get_param)ResolveFmodExport("FMOD5_DSP_GetParameterData");
    p_dsp_release = (pfn_dsp_release)ResolveFmodExport("FMOD5_DSP_Release");
    if (!g_intptrClass) g_intptrClass = p_class_from_name(GetImage("mscorlib.dll"), "System", "IntPtr");
    if (!p_create_sound) { Log("fmod: exports missing"); return; }
    void* img = GetImage("FMODUnity.dll");
    if (!img) { Log("fmod: no FMODUnity image"); return; }
    void* cls = p_class_from_name(img, "FMODUnity", "RuntimeManager");
    void* mi = cls ? p_class_get_method_from_name(cls, "get_CoreSystem", 0) : nullptr;
    if (!mi) { Log("fmod: get_CoreSystem missing"); return; }
    void* exc = nullptr;
    void* boxed = p_runtime_invoke(mi, nullptr, nullptr, &exc);
    if (exc || !boxed) { Log("fmod: get_CoreSystem threw"); return; }
    void* raw = p_object_unbox(boxed);
    if (!raw) { Log("fmod: unbox failed"); return; }
    g_fmodSystem = *(void**)raw;
    Log("fmod: system %p", g_fmodSystem);
}

static double CallDspTime(void* audioManager) {
    if (!m_audio_dsptime || !audioManager) return 0.0;
    void* exc = nullptr;
    void* r = p_runtime_invoke(m_audio_dsptime, audioManager, nullptr, &exc);
    if (exc || !r) return 0.0;
    double* v = (double*)p_object_unbox(r);
    return v ? *v : 0.0;
}

static void StopCustomAudio() {
    if (g_fftDsp && p_dsp_release) { p_dsp_release(g_fftDsp); g_fftDsp = nullptr; }
    if (g_customChannel && p_channel_stop) { p_channel_stop(g_customChannel); g_customChannel = nullptr; }
    g_customSound = nullptr;
    g_customActive = false;
}

static std::string FolderFromAudioName(const std::string& nm) {
    size_t a = nm.find('/');
    size_t b = (a == std::string::npos) ? std::string::npos : nm.find('/', a + 1);
    if (a == std::string::npos || b == std::string::npos) return std::string();
    return LowerAscii(nm.substr(a + 1, b - a - 1));
}

static void StopGameMusic(void* audioManager) {
    if (!audioManager) return;
    // preview BGM lives in AudioManager.bgmInstance (0x18), not musicBgmInstance (0x88)
    void* h = *(void**)((uint8_t*)audioManager + 0x18);
    if (!h) return;  // nothing playing: skip the native stop and the managed stop call
    if (p_studio_stop) p_studio_stop(h, 0 /*IMMEDIATE*/);
    if (!g_stopSite.target) return;
    EnterCriticalSection(&g_cs);
    UnpatchTarget(g_stopSite);
    typedef void (*fn)(void*, void*);
    ((fn)g_stopSite.target)(audioManager, g_mi_stop);
    PatchTarget(g_stopSite);
    LeaveCriticalSection(&g_cs);

}

static volatile LONG g_prefetchStarted = 0;

static unsigned __stdcall PrefetchProc(void*) {
    Sleep(300);
    if (!g_fmodSystem) { Log("prefetch: no fmod system"); return 0; }
    Log("prefetch: system %p, %d files", g_fmodSystem, (int)g_audio.size());
    for (auto& kv : g_audio) {
        std::string path = Narrow(kv.second->file);
        bool have = false;
        EnterCriticalSection(&g_cs);
        have = g_soundCache.find(path) != g_soundCache.end();
        LeaveCriticalSection(&g_cs);
        if (have) continue;
        LARGE_INTEGER qf, a, b;
        QueryPerformanceFrequency(&qf);
        QueryPerformanceCounter(&a);
        void* snd = nullptr;
        unsigned int mode = 0x00000002u | 0x00000008u | 0x00000001u;
        int r = -1;
        for (int attempt = 0; attempt < 100; ++attempt) {
            r = p_create_sound(g_fmodSystem, path.c_str(), mode, nullptr, &snd);
            if (r == 0 && snd) break;
            snd = nullptr;
            if (attempt == 0) Log("prefetch: %s ret=%d, retrying", path.c_str(), r);
            Sleep(100);
        }
        QueryPerformanceCounter(&b);
        if (r == 0 && snd) {
            EnterCriticalSection(&g_cs);
            g_soundCache[path] = snd;
            LeaveCriticalSection(&g_cs);
        }
        Log("prefetch: %s (r=%d) %s in %.1fms", r == 0 ? "ok" : "fail", r, path.c_str(),
            (double)(b.QuadPart - a.QuadPart) * 1000.0 / (double)qf.QuadPart);
    }
    return 0;
}

static void StartPrefetch() {
    if (!g_fmodSystem || !p_create_sound) return;
    if (InterlockedExchange(&g_prefetchStarted, 1) != 0) return;
    uintptr_t h = _beginthreadex(nullptr, 0, PrefetchProc, nullptr, 0, nullptr);
    if (h) CloseHandle((HANDLE)h);
    Log("prefetch: started");
}

static bool StartCustomAudio(void* audioManager, bool preview, const std::string& folder) {
    LARGE_INTEGER sfreq, s0, s1;
    QueryPerformanceFrequency(&sfreq);
    QueryPerformanceCounter(&s0);
    ResolveFmodApis();
    if (!g_fmodSystem || !p_create_sound) { Log("audio: fmod unavailable"); return false; }
    auto it = g_audio.find(folder);
    if (it == g_audio.end()) return false;
    StartPrefetch();
    if (g_customActive) StopCustomAudio();
    StopGameMusic(audioManager);
    std::string path = Narrow(it->second->file);
    unsigned int mode = 0x00000002u /*CREATESTREAM*/ | 0x00000008u /*2D*/ | 0x00000001u /*LOOP_OFF*/;
    void* sound = nullptr;
    EnterCriticalSection(&g_cs);
    auto cit = g_soundCache.find(path);
    bool cached = (cit != g_soundCache.end());
    void* cachedSound = cached ? cit->second : nullptr;
    LeaveCriticalSection(&g_cs);
    LARGE_INTEGER qfreq, q0, q1;
    QueryPerformanceFrequency(&qfreq);
    QueryPerformanceCounter(&q0);
    if (cached) {
        sound = cachedSound;
    } else {
        int r = p_create_sound(g_fmodSystem, path.c_str(), mode, nullptr, &sound);
        if (r != 0 || !sound) { Log("audio: createSound=%d", r); return false; }
        EnterCriticalSection(&g_cs);
        g_soundCache[path] = sound;
        LeaveCriticalSection(&g_cs);
    }
    QueryPerformanceCounter(&q1);
    double openMs = (double)(q1.QuadPart - q0.QuadPart) * 1000.0 / (double)qfreq.QuadPart;
    Log("audio: sound %s in %.1fms (cached=%d)", path.c_str(), openMs, cached ? 1 : 0);
    int rate = 48000, spk = 0, raw2 = 0;
    if (p_get_format) p_get_format(g_fmodSystem, &rate, &spk, &raw2);
    void* group = nullptr;
    if (p_get_master) p_get_master(g_fmodSystem, &group);
    unsigned long long hi = 0, lo = 0;
    if (p_group_clock && group) p_group_clock(group, &hi, &lo);
    unsigned long long startClock = lo + (unsigned long long)(kAudioLead * (double)rate);
    void* chan = nullptr;
    int pr = p_play_sound(g_fmodSystem, sound, nullptr, 1, &chan);
    if (pr != 0 || !chan) { Log("audio: playSound=%d", pr); return false; }
    if (preview) {
        if (p_channel_setpos) p_channel_setpos(chan, 30000u, 1 /*MS*/);
    } else {
        if (p_set_delay) p_set_delay(chan, startClock, 0, 1);
    }
    if (p_set_paused) p_set_paused(chan, 0);
    // no per-song FFT DSP: the game already meters the master channel group,
    // and creating/releasing a DSP on every preview showed up as a hitch.
    unsigned int ms = 0;
    if (p_sound_length) p_sound_length(sound, &ms, 1 /*MS*/);
    double t0 = CallDspTime(audioManager);
    g_customSound = sound;
    g_customChannel = chan;
    g_customStartDsp = t0 + kAudioLead;
    g_customLength = (float)(ms / 1000.0);
    g_customActive = true;
    QueryPerformanceCounter(&s1);
    double totalMs = (double)(s1.QuadPart - s0.QuadPart) * 1000.0 / (double)sfreq.QuadPart;
    if (!preview || totalMs > 15.0) {
        Log("audio: %s %s at clock %llu (t0 %.3f, len %.2fs, %.1fms)", preview ? "preview" : "playing",
            path.c_str(), startClock, t0, g_customLength, totalMs);
    }
    return true;
}

// ---------------- detour dispatcher ----------------
// regs: [0]=r11 [1]=r10 [2]=r9 [3]=r8 [4]=rdx [5]=rcx [6]=rax [7]=flags
extern "C" void* DetourCommon(uint64_t* regs, int id) {
    const bool busy = InterlockedCompareExchange(&g_initializing, 1, 1) == 1;
    bool ready = InterlockedCompareExchange(&g_initialized, 1, 1) == 1;

    if (!ready && !busy) {
        if (InterlockedCompareExchange(&g_initializing, 1, 0) == 0) {
            EnterCriticalSection(&g_cs);
            bool ok = InitializeMod();
            LeaveCriticalSection(&g_cs);
            if (ok) InterlockedExchange(&g_initialized, 1);
            InterlockedExchange(&g_initializing, 0);
            // first intercepted load may itself be the chart table:
            // initialise first, then serve it instead of missing it.
            ready = InterlockedCompareExchange(&g_initialized, 1, 1) == 1;
        }
    }

    if (id == HOOK_LOAD) {
        Il2CppString* pathObj = (Il2CppString*)(uintptr_t)regs[5];
        if (ready && pathObj) {
            std::string key = Il2CppStringToAsciiLower(pathObj);
            // track the song folder from ANY chart load (built-in or mod),
            // otherwise the preview hook-up plays the previous song's audio
            if (key.rfind("musicgame/", 0) == 0) {
                size_t a = key.find('/');
                size_t b = (a == std::string::npos) ? std::string::npos : key.find('/', a + 1);
                if (a != std::string::npos && b != std::string::npos && key.compare(b + 1, 5, "data_") == 0) {
                    for (auto& kv : g_covers) { kv.second->sprite = nullptr; kv.second->tex = nullptr; }
                    std::string nf = key.substr(a + 1, b - a - 1);
                    if (nf != g_currentFolder) {
                        g_currentFolder = nf;
                        g_autoChecked = false;
                        g_autoEnabled = false;
                        g_autoLast = -1;
                    }
                }
            }
            auto cit = g_covers.find(key);
            if (cit != g_covers.end()) {
                Cover* c = cit->second;
                void* sprite = c->sprite;
                if (!sprite) {
                    if (!c->tex) c->tex = BuildTextureFor(c);
                    sprite = c->tex ? BuildSpriteFromTex(c) : nullptr;
                }
                if (sprite) return sprite;
            }
            auto it = g_entries.find(key);
            if (it != g_entries.end() && it->second->fake) {
                // key = musicgame/<folder>/data_XX -> remember the folder
                size_t a = key.find('/');
                size_t b = key.find('/', a + 1);
                if (a != std::string::npos && b != std::string::npos) {
                    for (auto& kv : g_covers) { kv.second->sprite = nullptr; kv.second->tex = nullptr; }
                    std::string nf = key.substr(a + 1, b - a - 1);
                    if (nf != g_currentFolder) { g_autoEnabled = false; g_autoChecked = false; g_autoLast = -1; }
                    g_currentFolder = nf;
                }
                return it->second->fake;
            }
            if (key == "rhyhmusic" && g_table_fake) {
                static bool loggedTable = false;
                if (!loggedTable) { loggedTable = true; Log("table: served merged table (%d songs)", (int)g_audio.size() + 0); }
                return g_table_fake;
            }
        }
        void* arg0 = (void*)(uintptr_t)regs[5];
        void* arg1 = (void*)(uintptr_t)regs[4];
        void* methodInfo = (void*)(uintptr_t)regs[3];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_loadSite);
        typedef void* (*fn)(void*, void*, void*);
        void* r = ((fn)g_loadSite.target)(arg0, arg1, methodInfo);
        PatchTarget(g_loadSite);
        LeaveCriticalSection(&g_cs);
        return r;
    }
    if (id == HOOK_GETTEXT) {
        void* self = (void*)(uintptr_t)regs[5];
        if (ready && self) {
            auto rt = g_real_text_map.find(self);
            if (rt != g_real_text_map.end()) return rt->second;
            auto it = g_fake_map.find(self);
            if (it != g_fake_map.end() && it->second->text) return it->second->text;
            if (self == g_table_fake && g_table_text) return g_table_text;
        }
        void* methodInfo = (void*)(uintptr_t)regs[4];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_textSite);
        typedef void* (*fn)(void*, void*);
        void* r = ((fn)g_textSite.target)(self, methodInfo);
        PatchTarget(g_textSite);
        LeaveCriticalSection(&g_cs);
        // Unity may hand out a fresh TextAsset wrapper per load, so object
        // identity is not reliable: recognise the chart table by its header.
        if (ready && r && r != g_table_text && g_table_text && TextLooksLikeTable(r)) {
            static bool loggedTable = false;
            if (!loggedTable) { loggedTable = true; Log("table: merged table served by content match"); }
            return g_table_text;
        }
        return r;
    }
    if (id == HOOK_PLAY_SCHED || id == HOOK_PLAY_DATA_SCHED) {
        PatchSite& site = (id == HOOK_PLAY_SCHED) ? g_playSchedSite : g_playDataSchedSite;
        void* audioMgr = (void*)(uintptr_t)regs[5];
        if (!g_currentFolder.empty() && g_audio.find(g_currentFolder) != g_audio.end()) {
            if (StartCustomAudio(audioMgr, false, g_currentFolder)) return (void*)(uintptr_t)1;
        }
        StopCustomAudio();
        // instance method: rcx=this, rdx=name, r8=bool, r9=MethodInfo
        void* self = (void*)(uintptr_t)regs[5];
        void* name = (void*)(uintptr_t)regs[4];
        uint8_t flag = (uint8_t)(regs[3] & 0xFF);
        void* methodInfo = (void*)(uintptr_t)regs[2];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(site);
        typedef bool (*fn)(void*, void*, uint8_t, void*);
        bool r = ((fn)site.target)(self, name, flag, methodInfo);
        PatchTarget(site);
        LeaveCriticalSection(&g_cs);
        return (void*)(uintptr_t)(r ? 1 : 0);
    }
    if (id == HOOK_RGM) {
        void* self = (void*)(uintptr_t)regs[5];
        void* methodInfo = (void*)(uintptr_t)regs[4];
        if (self && !g_autoChecked) {
            g_autoChecked = true;
            bool globalOn = false;
            std::wstring gmark = ExeDir() + L"/Mods/LoveWMC/autoplay_all.txt";
            DWORD gattr = GetFileAttributesW(gmark.c_str());
            globalOn = (gattr != INVALID_FILE_ATTRIBUTES && !(gattr & FILE_ATTRIBUTE_DIRECTORY));
            bool perSong = false;
            if (!g_currentFolder.empty()) {
                std::wstring marker = ExeDir() + L"/Mods/LoveWMC/songs/" + Widen(g_currentFolder) + L"/autoplay.txt";
                DWORD attr = GetFileAttributesW(marker.c_str());
                perSong = (attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY));
            }
            g_autoEnabled = globalOn || perSong;
            int now = g_autoEnabled ? 1 : 0;
            if (now != g_autoLast) {
                g_autoLast = now;
                Log("autoplay: global=%d folder=%s per=%d -> %d", globalOn ? 1 : 0, g_currentFolder.c_str(),
                    perSong ? 1 : 0, now);
            }
        }
        if (self) *(uint8_t*)((uint8_t*)self + 0x3CB) = g_autoEnabled ? 1 : 0;
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_rgmSite);
        typedef void (*fn)(void*, void*);
        ((fn)g_rgmSite.target)(self, methodInfo);
        PatchTarget(g_rgmSite);
        LeaveCriticalSection(&g_cs);
        return nullptr;
    }
    if (id == HOOK_PLAYING) {
        if (g_customActive) return (void*)(uintptr_t)1;
        void* self = (void*)(uintptr_t)regs[5];
        void* methodInfo = (void*)(uintptr_t)regs[4];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_playingSite);
        typedef bool (*fn)(void*, void*);
        bool r = ((fn)g_playingSite.target)(self, methodInfo);
        PatchTarget(g_playingSite);
        LeaveCriticalSection(&g_cs);
        return (void*)(uintptr_t)(r ? 1 : 0);
    }
    if (id == HOOK_VIS) {
        // DynamicAudioVisualizer.GetSpectrumData(ref DSP_PARAMETER_FFT)
        void* refStruct = (void*)(uintptr_t)regs[4];
        if (g_customActive && g_fftDsp && refStruct && p_dsp_get_param && g_intptrClass) {
            void* data = nullptr;
            unsigned int len = 0;
            int r = p_dsp_get_param(g_fftDsp, 4 /*SPECTRUMDATA*/, &data, &len, nullptr, 0);
            if (r == 0 && data) {
                int nlen = *(int*)((uint8_t*)data + 0);
                int nch = *(int*)((uint8_t*)data + 4);
                void** spec = (void**)((uint8_t*)data + 8);
                static int visLog = 0;
                if ((visLog++ % 120) == 0) Log("vis: r=%d len=%d nch=%d bytes=%u", r, nlen, nch, len);
                if (nlen > 0 && nch > 0 && nch <= 32) {
                    if (!g_fftArr) {
                        g_fftArr = p_array_new(g_intptrClass, 32);
                        if (g_fftArr) p_gchandle_new(g_fftArr, 0);
                    }
                    if (g_fftArr) {
                        void** dst = (void**)((uint8_t*)g_fftArr + 0x20);
                        for (int i = 0; i < 32; ++i) dst[i] = (i < nch) ? spec[i] : nullptr;
                        *(int*)((uint8_t*)refStruct + 16) = nlen;
                        *(int*)((uint8_t*)refStruct + 20) = nch;
                        *(void**)((uint8_t*)refStruct + 24) = g_fftArr;
                        return (void*)(uintptr_t)1;
                    }
                }
            }
        }
        void* self = (void*)(uintptr_t)regs[5];
        void* methodInfo = (void*)(uintptr_t)regs[3];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_visSite);
        typedef bool (*fn)(void*, void*, void*);
        bool r2 = ((fn)g_visSite.target)(self, refStruct, methodInfo);
        PatchTarget(g_visSite);
        LeaveCriticalSection(&g_cs);
        return (void*)(uintptr_t)(r2 ? 1 : 0);
    }
    if (id == HOOK_PLAYDATA) {
        // preview: name is "MusicGame/<folder>/<event>"
        void* audioMgr = (void*)(uintptr_t)regs[5];
        void* nameObj = (void*)(uintptr_t)regs[4];
        std::string folder;
        if (nameObj) {
            std::string nm = Il2CppStringToUtf8((Il2CppString*)nameObj);
            size_t a = nm.find('/');
            size_t b = (a == std::string::npos) ? std::string::npos : nm.find('/', a + 1);
            if (a != std::string::npos && b != std::string::npos) folder = LowerAscii(nm.substr(a + 1, b - a - 1));
        }
        bool matched = !folder.empty() && g_audio.find(folder) != g_audio.end();
        // no per-selection logging: every line is a file write on the main
        // thread and shows up as a stutter when scrolling the song list.
        if (matched) {
            if (StartCustomAudio(audioMgr, true, folder)) return nullptr;
        }
        StopCustomAudio();
        void* methodInfo = (void*)(uintptr_t)regs[2];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_playDataBgmSite);
        typedef void (*fn)(void*, void*, uint8_t, void*);
        ((fn)g_playDataBgmSite.target)(audioMgr, nameObj, (uint8_t)(regs[3] & 0xFF), methodInfo);
        PatchTarget(g_playDataBgmSite);
        LeaveCriticalSection(&g_cs);
        return nullptr;
    }
    if (id == HOOK_STARTTIME) {
        void* self = (void*)(uintptr_t)regs[5];
        double* out = (double*)(uintptr_t)regs[4];
        if (g_customActive) {
            if (out) *out = g_customStartDsp;
            return (void*)(uintptr_t)1;
        }
        void* methodInfo = (void*)(uintptr_t)regs[3];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_startSite);
        typedef bool (*fn)(void*, double*, void*);
        bool r = ((fn)g_startSite.target)(self, out, methodInfo);
        PatchTarget(g_startSite);
        LeaveCriticalSection(&g_cs);
        return (void*)(uintptr_t)(r ? 1 : 0);
    }
    if (id == HOOK_STOP) {
        if (g_customActive) { Log("audio: stop (custom)"); StopCustomAudio(); return nullptr; }
        void* self = (void*)(uintptr_t)regs[5];
        void* methodInfo = (void*)(uintptr_t)regs[4];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_stopSite);
        typedef void (*fn)(void*, void*);
        ((fn)g_stopSite.target)(self, methodInfo);
        PatchTarget(g_stopSite);
        LeaveCriticalSection(&g_cs);
        return nullptr;
    }
    if (id == HOOK_PAUSE) {
        if (g_customActive) {
            if (g_customChannel && p_set_paused) p_set_paused(g_customChannel, (regs[4] & 0xFF) ? 1 : 0);
            return nullptr;
        }
        void* self = (void*)(uintptr_t)regs[5];
        uint8_t arg = (uint8_t)(regs[4] & 0xFF);
        void* methodInfo = (void*)(uintptr_t)regs[3];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_pauseSite);
        typedef void (*fn)(void*, uint8_t, void*);
        ((fn)g_pauseSite.target)(self, arg, methodInfo);
        PatchTarget(g_pauseSite);
        LeaveCriticalSection(&g_cs);
        return nullptr;
    }
    if (id == HOOK_SEEK) {
        if (g_customActive) return nullptr;
        void* self = (void*)(uintptr_t)regs[5];
        int arg = (int)regs[4];
        void* methodInfo = (void*)(uintptr_t)regs[3];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_seekSite);
        typedef void (*fn)(void*, int, void*);
        ((fn)g_seekSite.target)(self, arg, methodInfo);
        PatchTarget(g_seekSite);
        LeaveCriticalSection(&g_cs);
        return nullptr;
    }
    return nullptr;
}

extern "C" double DetourDouble(uint64_t* regs, int id) {
    if (id == HOOK_DSP) {
        void* self = (void*)(uintptr_t)regs[5];
        void* methodInfo = (void*)(uintptr_t)regs[4];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_dspSite);
        typedef double (*fn)(void*, void*);
        double r = ((fn)g_dspSite.target)(self, methodInfo);
        PatchTarget(g_dspSite);
        LeaveCriticalSection(&g_cs);
        return r;
    }
    return 0.0;
}

extern "C" float DetourFloat(uint64_t* regs, int id) {
    if (id == HOOK_BGMLEN) {
        if (g_customActive) return g_customLength;
        void* self = (void*)(uintptr_t)regs[5];
        void* methodInfo = (void*)(uintptr_t)regs[4];
        EnterCriticalSection(&g_cs);
        UnpatchTarget(g_lenSite);
        typedef float (*fn)(void*, void*);
        float r = ((fn)g_lenSite.target)(self, methodInfo);
        PatchTarget(g_lenSite);
        LeaveCriticalSection(&g_cs);
        return r;
    }
    return 0.0f;
}

static void ResolveAudioApis() {
    if (m_dsp_time && m_clip_create && m_src_playsched) return;
    void* coreImg = GetImage("UnityEngine.CoreModule.dll");
    void* audioImg = GetImage("UnityEngine.AudioModule.dll");
    if (!audioImg) audioImg = GetImage("UnityEngine.AudioModule");
    Log("audio resolve: core=%p audio=%p", coreImg, audioImg);
    if (audioImg) {
        g_audioSettingsClass = p_class_from_name(audioImg, "UnityEngine", "AudioSettings");
        g_audioClipClass = p_class_from_name(audioImg, "UnityEngine", "AudioClip");
        g_audioSourceClass = p_class_from_name(audioImg, "UnityEngine", "AudioSource");
    }
    if (coreImg) g_gameObjectClass = p_class_from_name(coreImg, "UnityEngine", "GameObject");
    void* objectClass = coreImg ? p_class_from_name(coreImg, "UnityEngine", "Object") : nullptr;
    g_floatClass = p_class_from_name(GetImage("mscorlib.dll"), "System", "Single");
    Log("audio resolve: classes settings=%p clip=%p src=%p go=%p", g_audioSettingsClass, g_audioClipClass, g_audioSourceClass, g_gameObjectClass);
    if (g_audioSettingsClass) m_dsp_time = p_class_get_method_from_name(g_audioSettingsClass, "get_dspTime", 0);
    if (g_audioClipClass) {
        m_clip_create = p_class_get_method_from_name(g_audioClipClass, "Create", 5);
        m_clip_setdata = p_class_get_method_from_name(g_audioClipClass, "SetData", 2);
        m_clip_getlength = p_class_get_method_from_name(g_audioClipClass, "get_length", 0);
    }
    if (g_gameObjectClass) {
        m_go_ctor = p_class_get_method_from_name(g_gameObjectClass, ".ctor", 1);
        m_go_addcomponent = p_class_get_method_from_name(g_gameObjectClass, "AddComponent", 1);
    }
    if (objectClass) m_dontdestroy = p_class_get_method_from_name(objectClass, "DontDestroyOnLoad", 1);
    if (g_audioSourceClass) {
        m_src_setclip = p_class_get_method_from_name(g_audioSourceClass, "set_clip", 1);
        m_src_playsched = p_class_get_method_from_name(g_audioSourceClass, "PlayScheduled", 1);
        m_src_stop = p_class_get_method_from_name(g_audioSourceClass, "Stop", 0);
        m_src_pause = p_class_get_method_from_name(g_audioSourceClass, "Pause", 0);
        m_src_unpause = p_class_get_method_from_name(g_audioSourceClass, "UnPause", 0);
        m_src_setvolume = p_class_get_method_from_name(g_audioSourceClass, "set_volume", 1);
    }
    Log("audio apis: dsp=%p clip=%p setdata=%p src=%p", m_dsp_time, m_clip_create, m_clip_setdata, m_src_playsched);
}

static void* ResolveAudioManagerMethod(const char* name, int argc) {
    void* img = GetImage("Assembly-CSharp.dll");
    if (!img) return nullptr;
    void* cls = p_class_from_name(img, "", "AudioManager");
    if (!cls) return nullptr;
    return p_class_get_method_from_name(cls, name, argc);
}

static void InstallAudioHooks() {
    struct Item { const char* name; int argc; PatchSite* site; void* detour; int id; };
    Item items[] = {
        { "PlayMusicBGMScheduled", 2, &g_playSchedSite, (void*)DetourCommon, HOOK_PLAY_SCHED },
        { "PlayMusicDataBGMScheduled", 2, &g_playDataSchedSite, (void*)DetourCommon, HOOK_PLAY_DATA_SCHED },
        { "PlayMusicDataBGM", 2, &g_playDataBgmSite, (void*)DetourCommon, HOOK_PLAYDATA },
        { "PlayMusicBGM", 2, &g_playBgmSite, (void*)DetourCommon, HOOK_PLAYDATA },
        { "IsMusicBGMPlaying", 0, &g_playingSite, (void*)DetourCommon, HOOK_PLAYING },
        { "TryGetMusicBGMStartTime", 1, &g_startSite, (void*)DetourCommon, HOOK_STARTTIME },
        { "StopMusicBGM", 0, &g_stopSite, (void*)DetourCommon, HOOK_STOP },
        { "PauseMusicBGM", 1, &g_pauseSite, (void*)DetourCommon, HOOK_PAUSE },
        { "SeekMusicBGM", 1, &g_seekSite, (void*)DetourCommon, HOOK_SEEK },
        { "GetMusicBGMLength", 0, &g_lenSite, (void*)DetourFloat, HOOK_BGMLEN },
    };
    {
        void* mi = ResolveAudioManagerMethod("get_DspTime", 0);
        if (mi) m_audio_dsptime = mi;
        g_mi_stop = ResolveAudioManagerMethod("StopMusicBGM", 0);
        Log("audio hook: get_DspTime %p stop %p", mi, g_mi_stop);
    }
    for (auto& it : items) {
        void* mi = ResolveAudioManagerMethod(it.name, it.argc);
        if (!mi) { Log("audio hook: %s not found", it.name); continue; }
        void* target = *(void**)mi;
        if (!target) { Log("audio hook: %s has no code pointer", it.name); continue; }
        it.site->target = target;
        memcpy(it.site->orig, target, 5);
        it.site->relay = BuildRelay(it.detour, it.id, target);
        if (!it.site->relay) { Log("audio hook: relay failed for %s", it.name); continue; }
        PatchTarget(*it.site);
        Log("audio hook: patched %s", it.name);
    }
    {
        void* img = GetImage("Assembly-CSharp.dll");
        void* cls = img ? p_class_from_name(img, "", "RhythmGameManager") : nullptr;
        void* mi = cls ? p_class_get_method_from_name(cls, "Update", 0) : nullptr;
        if (mi && *(void**)mi) {
            g_rgmSite.target = *(void**)mi;
            memcpy(g_rgmSite.orig, g_rgmSite.target, 5);
            g_rgmSite.relay = BuildRelay((void*)DetourCommon, HOOK_RGM, g_rgmSite.target);
            if (g_rgmSite.relay) { PatchTarget(g_rgmSite); Log("autoplay hook: patched RGM.Update"); }
        } else Log("autoplay hook: RGM.Update not found");
    }
    {
        void* img = GetImage("Assembly-CSharp.dll");
        void* cls = img ? p_class_from_name(img, "", "DynamicAudioVisualizer") : nullptr;
        void* mi = cls ? p_class_get_method_from_name(cls, "GetSpectrumData", 1) : nullptr;
        if (mi && *(void**)mi) {
            g_visSite.target = *(void**)mi;
            memcpy(g_visSite.orig, g_visSite.target, 5);
            g_visSite.relay = BuildRelay((void*)DetourCommon, HOOK_VIS, g_visSite.target);
            if (g_visSite.relay) { PatchTarget(g_visSite); Log("audio hook: patched GetSpectrumData"); }
        } else {
            Log("audio hook: GetSpectrumData not found");
        }
    }
}

// ---------------- install ----------------
// RVAs for LoveWMC build 27314921 (2026-12-13 update; Unity 2021.3.8f1 / il2cpp metadata v29)
static const uint32_t kResourcesLoadRva = 0x1856480;
static const uint32_t kTextAssetGetTextRva = 0x185a980;

static bool InstallPatches() {
    Log("install: waiting for GameAssembly");
    Sleep(4000);
    for (int i = 0; i < 120 && !g_gameassembly; ++i) {
        g_gameassembly = GetModuleHandleA("GameAssembly.dll");
        if (!g_gameassembly) { if (i % 5 == 0) Log("install: still waiting (%d)", i); Sleep(1000); }
    }
    Log("install: module %p", g_gameassembly);
    if (!g_gameassembly) { Log("install: GameAssembly not found"); return false; }
    uint8_t* base = (uint8_t*)g_gameassembly;
    void* loadPtr = base + kResourcesLoadRva;
    void* textPtr = base + kTextAssetGetTextRva;
    static const uint8_t loadSig[5] = { 0x48, 0x89, 0x5C, 0x24, 0x08 };
    static const uint8_t textSig[5] = { 0x40, 0x53, 0x48, 0x83, 0xEC };
    if (memcmp(loadPtr, loadSig, 5) != 0) { Log("install: Resources.Load prologue mismatch"); return false; }
    if (memcmp(textPtr, textSig, 5) != 0) { Log("install: get_text prologue mismatch"); return false; }
    g_loadSite.target = loadPtr;
    g_textSite.target = textPtr;
    memcpy(g_loadSite.orig, loadPtr, 5);
    memcpy(g_textSite.orig, textPtr, 5);
    g_loadSite.relay = BuildRelay((void*)DetourCommon, HOOK_LOAD, loadPtr);
    g_textSite.relay = BuildRelay((void*)DetourCommon, HOOK_GETTEXT, textPtr);
    if (!g_loadSite.relay || !g_textSite.relay) { Log("install: relay allocation failed"); return false; }
    PatchTarget(g_loadSite);
    PatchTarget(g_textSite);
    Log("install: patched %p and %p", loadPtr, textPtr);
    return true;
}

static unsigned __stdcall InitThread(void*) {
    std::wstring modDir = ExeDir() + L"/Mods/LoveWMC";
    CreateDirectoryW((ExeDir() + L"/Mods").c_str(), nullptr);
    CreateDirectoryW(modDir.c_str(), nullptr);
    g_logPath = Narrow(modDir + L"/mod.log");
    DeleteFileA(g_logPath.c_str());
    InitializeCriticalSection(&g_cs);
    Log("LoveWMC chart loader starting");
    InstallPatches();
    Log("loader idle");
    return 0;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hModule);
        unsigned tid = 0;
        g_thread = (HANDLE)_beginthreadex(nullptr, 0, InitThread, nullptr, 0, &tid);
    } else if (reason == DLL_PROCESS_DETACH) {
        InterlockedExchange(&g_stop, 1);
    }
    return TRUE;
}
