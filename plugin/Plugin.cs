// LoveWMC ChartLoader - BepInEx 6 (IL2CPP) plugin.
//
// Port of the native version.dll mod. All il2cpp entry points and fields are
// resolved at runtime through the il2cpp exports of GameAssembly.dll, so game
// updates no longer need hardcoded RVAs. Hooks are 5-byte jumps into near
// relays; displaced bytes are restored around pass-through calls.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Diagnostics;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

[BepInPlugin("lwmc.chartloader", "LoveWMC ChartLoader", "1.0.0")]
public class ChartLoaderPlugin : BasePlugin
{
    public override void Load()
    {
        ChartLoader.Log = Log;
        Log.LogInfo("LoveWMC ChartLoader plugin loading");
        try
        {
            ChartLoader.Boot();
        }
        catch (Exception e)
        {
            Log.LogError("boot failed: " + e);
        }
    }
}

internal static unsafe class ChartLoader
{
    internal static ManualLogSource Log;

    // ---------------- native interop ----------------
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    static extern IntPtr LoadLibraryA(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool VirtualProtect(IntPtr addr, UIntPtr size, uint protect, out uint old);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool VirtualFree(IntPtr addr, UIntPtr size, uint type);
    [DllImport("kernel32.dll")]
    static extern bool FlushInstructionCache(IntPtr process, IntPtr addr, UIntPtr size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    static IntPtr GA => _ga;
    static IntPtr _ga;

    static IntPtr Proc(string name) => GetProcAddress(_ga, name);

    static T H<T>(string name) where T : Delegate
    {
        IntPtr p = Proc(name);
        if (p == IntPtr.Zero) throw new Exception("il2cpp export missing: " + name);
        return Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    // il2cpp exports
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_domain_get();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_thread_attach(IntPtr domain);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_domain_assembly_open(IntPtr domain, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_assembly_get_image(IntPtr asm);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_class_from_name(IntPtr img, [MarshalAs(UnmanagedType.LPUTF8Str)] string ns, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_class_get_method_from_name(IntPtr cls, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int argc);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_class_get_field_from_name(IntPtr cls, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_field_get_offset(IntPtr field);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_class_get_type(IntPtr cls);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_type_get_object(IntPtr type);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_string_new_utf16(IntPtr chars, int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_object_new(IntPtr klass);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint fn_gchandle_new(IntPtr obj, int pinned);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_runtime_invoke(IntPtr method, IntPtr obj, IntPtr* args, out IntPtr exc);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_array_new(IntPtr klass, UIntPtr length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr fn_object_unbox(IntPtr obj);

    static fn_domain_get p_domain_get;
    static fn_thread_attach p_thread_attach;
    static fn_domain_assembly_open p_domain_assembly_open;
    static fn_assembly_get_image p_assembly_get_image;
    static fn_class_from_name p_class_from_name;
    static fn_class_get_method_from_name p_class_get_method_from_name;
    static fn_class_get_field_from_name p_class_get_field_from_name;
    static fn_field_get_offset p_field_get_offset;
    static fn_class_get_type p_class_get_type;
    static fn_type_get_object p_type_get_object;
    static fn_string_new_utf16 p_string_new_utf16;
    static fn_object_new p_object_new;
    static fn_gchandle_new p_gchandle_new;
    static fn_runtime_invoke p_runtime_invoke;
    static fn_array_new p_array_new;
    static fn_object_unbox p_object_unbox;

    // FMOD exports
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_sys_get_format(IntPtr sys, int* rate, int* spk, int* raw);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_sys_get_master(IntPtr sys, IntPtr* group);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_group_clock(IntPtr group, ulong* hi, ulong* lo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_sys_create_sound(IntPtr sys, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint mode, IntPtr exinfo, IntPtr* sound);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_sound_get_length(IntPtr sound, uint* ms, int isMs);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_sys_play_sound(IntPtr sys, IntPtr sound, IntPtr group, int paused, IntPtr* channel);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_channel_set_delay(IntPtr ch, ulong dsp, ulong stop, int stopBy);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_channel_set_paused(IntPtr ch, int paused);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_channel_stop(IntPtr ch);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_channel_is_playing(IntPtr ch, int* playing);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_channel_set_pos(IntPtr ch, uint pos, int byMs);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_studio_event_stop(IntPtr inst, int mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_sys_create_dsp(IntPtr sys, int type, IntPtr* dsp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_dsp_set_int(IntPtr dsp, int idx, int val);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_dsp_set_active(IntPtr dsp, int active);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_channel_add_dsp(IntPtr ch, int idx, IntPtr dsp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_dsp_get_param(IntPtr dsp, int idx, IntPtr* data, uint* len, IntPtr* outLen, int outLenSize);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_dsp_release(IntPtr dsp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_vca_get_volume(IntPtr vca, float* volume, float* finalVolume);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int pfn_channel_set_volume(IntPtr ch, float volume);

    static pfn_sys_get_format p_get_format;
    static pfn_sys_get_master p_get_master;
    static pfn_group_clock p_group_clock;
    static pfn_sys_create_sound p_create_sound;
    static pfn_sound_get_length p_sound_length;
    static pfn_sys_play_sound p_play_sound;
    static pfn_channel_set_delay p_set_delay;
    static pfn_channel_set_paused p_set_paused;
    static pfn_channel_stop p_channel_stop;
    static pfn_channel_is_playing p_channel_playing;
    static pfn_channel_set_pos p_channel_setpos;
    static pfn_studio_event_stop p_studio_stop;
    static pfn_sys_create_dsp p_create_dsp;
    static pfn_dsp_set_int p_dsp_set_int;
    static pfn_dsp_set_active p_dsp_set_active;
    static pfn_channel_add_dsp p_channel_add_dsp;
    static pfn_dsp_get_param p_dsp_get_param;
    static pfn_dsp_release p_dsp_release;
    static pfn_vca_get_volume p_vca_get_volume;
    static pfn_channel_set_volume p_channel_setvol;
    static IntPtr g_captureSlot;

    static T Hf<T>(IntPtr fmod, string name) where T : Delegate
    {
        IntPtr p = GetProcAddress(fmod, name);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    // ---------------- logging ----------------
    static string g_logPath;
    static readonly object g_logLock = new object();

    static void FileLog(string line)
    {
        try
        {
            lock (g_logLock)
            {
                File.AppendAllText(g_logPath, line + "\n", Encoding.UTF8);
            }
        }
        catch { }
    }

    static void L(string msg)
    {
        FileLog(msg);
    }

    static string ExeDir()
    {
        return Path.GetDirectoryName(Environment.ProcessPath ?? "");
    }

    // ---------------- patch engine ----------------
    const int HOOK_LOAD = 0, HOOK_GETTEXT = 1, HOOK_PLAY_SCHED = 2, HOOK_PLAY_DATA_SCHED = 3,
        HOOK_STARTTIME = 4, HOOK_STOP = 5, HOOK_PAUSE = 6, HOOK_SEEK = 7,
        HOOK_DSP = 8, HOOK_BGMLEN = 9, HOOK_PLAYDATA = 10, HOOK_VIS = 11, HOOK_PLAYING = 12, HOOK_RGM = 13,
        HOOK_SETTINGS_INIT = 14, HOOK_TOGGLE_SET = 16, HOOK_SHOW_MUSIC = 17, HOOK_SET_MUSIC_VOL = 19, HOOK_PLAYBGM = 20;

    sealed class PatchSite
    {
        public IntPtr target;
        public byte[] orig = new byte[5];
        public IntPtr relay;
    }

    static readonly PatchSite g_loadSite = new PatchSite();
    static readonly PatchSite g_textSite = new PatchSite();
    static readonly PatchSite g_playSchedSite = new PatchSite();
    static readonly PatchSite g_playDataSchedSite = new PatchSite();
    static readonly PatchSite g_stopSite = new PatchSite();
    static readonly PatchSite g_pauseSite = new PatchSite();
    static readonly PatchSite g_seekSite = new PatchSite();
    static readonly PatchSite g_startSite = new PatchSite();
    static readonly PatchSite g_lenSite = new PatchSite();
    static readonly PatchSite g_setMusicVolSite = new PatchSite();
    static readonly PatchSite g_playDataBgmSite = new PatchSite();
    static readonly PatchSite g_playBgmSite = new PatchSite();
    static readonly PatchSite g_playingSite = new PatchSite();
    static readonly PatchSite g_rgmSite = new PatchSite();
    static readonly PatchSite g_dspSite = new PatchSite();
    static readonly PatchSite g_visSite = new PatchSite();
    static readonly PatchSite g_settingInitSite = new PatchSite();
    static readonly PatchSite g_toggleSetSite = new PatchSite();
    static readonly PatchSite g_showMusicSite = new PatchSite();
    static readonly object g_cs = new object();

    static void WriteJump(IntPtr from, IntPtr to)
    {
        byte* p = (byte*)from;
        uint old;
        VirtualProtect(from, (UIntPtr)5, 0x40, out old);
        p[0] = 0xE9;
        long rel = (long)to - ((long)from + 5);
        *(int*)(p + 1) = (int)rel;
        VirtualProtect(from, (UIntPtr)5, old, out old);
        FlushInstructionCache((IntPtr)(-1), from, (UIntPtr)5);
    }

    static void PatchTarget(PatchSite s) => WriteJump(s.target, s.relay);

    static void UnpatchTarget(PatchSite s)
    {
        uint old;
        VirtualProtect(s.target, (UIntPtr)5, 0x40, out old);
        Marshal.Copy(s.orig, 0, s.target, 5);
        VirtualProtect(s.target, (UIntPtr)5, old, out old);
        FlushInstructionCache((IntPtr)(-1), s.target, (UIntPtr)5);
    }

    static IntPtr AllocNear(IntPtr target, byte[] code)
    {
        for (int i = 1; i < 8192; i++)
        {
            ulong delta = (ulong)i * 0x10000ul;
            ulong t = (ulong)target;
            ulong[] cand = { t + delta, t > delta ? t - delta : 0 };
            foreach (ulong c in cand)
            {
                if (c == 0) continue;
                IntPtr p = VirtualAlloc((IntPtr)(c & ~0xFFFul), (UIntPtr)code.Length, 0x3000, 0x40);
                if (p == IntPtr.Zero) continue;
                long d = (long)p - ((long)target + 5);
                if (d >= int.MinValue && d <= int.MaxValue)
                {
                    Marshal.Copy(code, 0, p, code.Length);
                    FlushInstructionCache((IntPtr)(-1), p, (UIntPtr)code.Length);
                    return p;
                }
                VirtualFree(p, UIntPtr.Zero, 0x8000);
            }
        }
        return IntPtr.Zero;
    }

    static void UninstallSite(PatchSite s)
    {
        if (s.target == IntPtr.Zero || s.relay == IntPtr.Zero) return;
        lock (g_cs) { UnpatchTarget(s); }
        s.relay = IntPtr.Zero;
        s.target = IntPtr.Zero;
    }

    static IntPtr BuildRelay(IntPtr detourFn, int id, IntPtr nearHint)
    {
        if (g_captureSlot == IntPtr.Zero) g_captureSlot = Marshal.AllocHGlobal(4);
        byte[] code = new byte[80];
        int o = 0;
        byte[] prefix = {
            0x9C, 0x50, 0x51, 0x52,
            0x41, 0x50, 0x41, 0x51,
            0x41, 0x52, 0x41, 0x53,
            0x48, 0x89, 0xE1,
            0xBA, 0, 0, 0, 0
        };
        Buffer.BlockCopy(prefix, 0, code, 0, prefix.Length);
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, code, 16, 4);
        o = prefix.Length;
        // mov r11, g_captureSlot ; movd [r11], xmm1  (capture first float argument)
        code[o++] = 0x49; code[o++] = 0xBB;
        Buffer.BlockCopy(BitConverter.GetBytes((long)g_captureSlot), 0, code, o, 8); o += 8;
        byte[] cap = { 0x66, 0x41, 0x0F, 0x7E, 0x0B };
        Buffer.BlockCopy(cap, 0, code, o, cap.Length); o += cap.Length;
        code[o++] = 0x48; code[o++] = 0xB8;
        Buffer.BlockCopy(BitConverter.GetBytes((long)detourFn), 0, code, o, 8); o += 8;
        byte[] tail = {
            0x48, 0x83, 0xEC, 0x28,
            0xFF, 0xD0,
            0x48, 0x83, 0xC4, 0x28,
            0x41, 0x5B, 0x41, 0x5A, 0x41, 0x59, 0x41, 0x58,
            0x5A, 0x59,
            0x48, 0x83, 0xC4, 0x08,
            0x9D, 0xC3
        };
        Buffer.BlockCopy(tail, 0, code, o, tail.Length); o += tail.Length;
        byte[] real = new byte[o];
        Buffer.BlockCopy(code, 0, real, 0, o);
        return AllocNear(nearHint, real);
    }

    static bool InstallSite(PatchSite s, IntPtr target, IntPtr detourFn, int id)
    {
        if (target == IntPtr.Zero) { L("install: null target"); AddFailure("hook target is null (id " + id + ")"); return false; }
        s.target = target;
        Marshal.Copy(target, s.orig, 0, 5);
        byte b0 = s.orig[0];
        if (b0 == 0xE9 || b0 == 0xEB || b0 == 0xE8 || b0 == 0xC3 || b0 == 0xCC || b0 == 0x00)
        {
            L("install: unexpected prologue " + b0.ToString("X2") + " at " + target + " (id " + id + ")");
            AddFailure("hook prologue mismatch at 0x" + target.ToString("X") + " (id " + id + ")");
            s.target = IntPtr.Zero;
            return false;
        }
        s.relay = BuildRelay(detourFn, id, target);
        if (s.relay == IntPtr.Zero) { L("install: relay failed"); AddFailure("hook relay allocation failed (id " + id + ")"); return false; }
        PatchTarget(s);
        return true;
    }

    // ---------------- state ----------------
    sealed class Entry { public string key; public string file; public IntPtr fake; public IntPtr text; }
    sealed class Cover { public string file; public IntPtr sprite; public IntPtr tex; }
    sealed class AudioSong { public string file; public IntPtr clip; }

    static readonly Dictionary<string, Entry> g_entries = new Dictionary<string, Entry>();
    static readonly Dictionary<IntPtr, Entry> g_fake_map = new Dictionary<IntPtr, Entry>();
    static readonly Dictionary<IntPtr, IntPtr> g_real_text_map = new Dictionary<IntPtr, IntPtr>();
    static readonly Dictionary<string, Cover> g_covers = new Dictionary<string, Cover>();
    static readonly Dictionary<string, AudioSong> g_audio = new Dictionary<string, AudioSong>();
    static readonly Dictionary<string, IntPtr> g_soundCache = new Dictionary<string, IntPtr>();

    static IntPtr g_textasset_class, g_texasset_get_text_mi, g_resources_load_mi, g_donor_cached_ptr, g_type_textasset_obj;
    static IntPtr g_byte_class, g_tex2d_class, g_tex_base_class, g_sprite_class;
    static IntPtr m_tex_ctor2, m_loadimage, m_sprite_create3, m_tex_getw, m_tex_geth;
    static IntPtr g_audioSettingsClass, g_audioClipClass, g_audioSourceClass, g_gameObjectClass, g_floatClass;
    static IntPtr m_audio_dsptime;
    static IntPtr g_mi_stop;
    static IntPtr g_table_fake, g_table_text;
    static string g_currentFolder = "";
    static bool g_customActive;
    static bool g_customPreview;
    static double g_customStartDsp;
    static float g_customLength;
    static float g_customFade = 1f;
    static float g_customBaseVol = 1f;
    static IntPtr g_lastAudioMgr;
    static int g_vcaMasterOff = -1, g_vcaMusicOff = -1;
    static IntPtr g_fmodSystem, g_customSound, g_customChannel, g_fftDsp, g_fftArr, g_intptrClass;
    static IntPtr g_autoFieldOff, g_bgmFieldOff;
    static bool g_autoEnabled, g_autoChecked;
    static int g_autoLast = -1;
    static int g_initialized, g_initializing, g_initFailed;
    static int g_prefetchStarted;
    static int g_rgmOff = -1;
    static int g_audioMgrBgmOff = -1;
    static bool g_tableLogged, g_tableMergedLogged;
    static bool g_updateDetected;
    static readonly List<string> g_failures = new List<string>();
    static int g_popupShown;
    static void AddFailure(string msg)
    {
        lock (g_failures)
        {
            if (g_failures.Contains(msg)) return;
            g_failures.Add(msg);
        }
        L("failure: " + msg);
    }
    static void MaybeShowUpdateFailurePopup()
    {
        if (!g_updateDetected) return;
        string[] items;
        lock (g_failures) { if (g_failures.Count == 0) return; items = g_failures.ToArray(); }
        if (Interlocked.Exchange(ref g_popupShown, 1) != 0) return;
        string details = "";
        for (int i = 0; i < items.Length && i < 8; i++) details += "- " + items[i] + "\n";
        string msg = "LoveWMC 模组加载失败，可能是因为游戏版本更新，请前往仓库下载最新版：\n" +
                     "https://github.com/TesterNaN/LoveWMC-ChartLoader/releases\n\n" +
                     "失败项：\n" + details + "\n详情见 Mods\\LoveWMC\\mod.log";
        L("game: showing update/failure popup (" + items.Length + " failures)");
        new Thread(() =>
        {
            try
            {
                Thread.Sleep(800);
                MessageBoxW(IntPtr.Zero, msg, "LoveWMC ChartLoader", 0x00040030);
            }
            catch { }
        }) { IsBackground = true }.Start();
    }

    // settings UI injection
    static bool g_uiInjected;
    static bool g_uiToggleState;
    static IntPtr g_uiToggle, g_uiText;
    static IntPtr m_instantiate2, m_get_component, m_text_set_text, m_toggle_set_isOn, m_transform_set_last;
    static IntPtr m_toggle_get_isOn, m_transform_get_parent, m_transform_get_child, m_component_get_go, m_component_get_transform;
    static IntPtr m_transform_set_position, m_transform_child_count, m_rect_set_size, g_uiToggleLabelText;
    static string g_uiLabelText = "自动演奏", g_uiToggleLabel = "";
    static IntPtr g_textClass, g_toggleClass;
    static int g_smSkipToggleOff = -1, g_smMusicGameGroupOff = -1;
    static int g_toggleIsOnOff = -1;

    // ---------------- helpers ----------------
    static string LowerAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s) sb.Append(c >= 'A' && c <= 'Z' ? (char)(c + 32) : c);
        return sb.ToString();
    }

    static IntPtr MakeString(string s)
    {
        IntPtr h = Marshal.StringToHGlobalUni(s);
        try
        {
            IntPtr obj = p_string_new_utf16(h, s.Length);
            if (obj != IntPtr.Zero) p_gchandle_new(obj, 0);
            return obj;
        }
        finally { Marshal.FreeHGlobal(h); }
    }

    static IntPtr MakeFake()
    {
        IntPtr obj = p_object_new(g_textasset_class);
        if (obj == IntPtr.Zero) return IntPtr.Zero;
        *(IntPtr*)(obj + 0x10) = g_donor_cached_ptr;
        p_gchandle_new(obj, 0);
        return obj;
    }

    static string Il2CppStringToUtf8(IntPtr s)
    {
        if (s == IntPtr.Zero) return "";
        int len = *(int*)(s + 0x10);
        if (len <= 0) return "";
        return Marshal.PtrToStringUni(s + 0x14, len);
    }

    static string Il2CppStringToAsciiLower(IntPtr s)
    {
        if (s == IntPtr.Zero) return "";
        int len = *(int*)(s + 0x10);
        var sb = new StringBuilder(len);
        IntPtr p = s + 0x14;
        for (int i = 0; i < len; i++)
        {
            char c = (char)(*(ushort*)(p + i * 2));
            char ch = c < 128 ? c : '?';
            if (ch >= 'A' && ch <= 'Z') ch = (char)(ch + 32);
            sb.Append(ch);
        }
        return sb.ToString();
    }

    static IntPtr RawResourcesLoad(string path)
    {
        IntPtr pathStr = MakeString(path);
        if (pathStr == IntPtr.Zero) return IntPtr.Zero;
        IntPtr* args = stackalloc IntPtr[2];
        args[0] = pathStr;
        args[1] = g_type_textasset_obj;
        IntPtr exc;
        IntPtr obj = p_runtime_invoke(g_resources_load_mi, IntPtr.Zero, args, out exc);
        if (exc != IntPtr.Zero) return IntPtr.Zero;
        return obj;
    }

    static string RawGetText(IntPtr textasset)
    {
        if (textasset == IntPtr.Zero) return "";
        IntPtr exc;
        IntPtr s = p_runtime_invoke(g_texasset_get_text_mi, textasset, null, out exc);
        if (exc != IntPtr.Zero || s == IntPtr.Zero) return "";
        return Il2CppStringToUtf8(s);
    }

    static IntPtr GetImage(string asmName)
    {
        IntPtr domain = p_domain_get();
        if (domain == IntPtr.Zero) return IntPtr.Zero;
        p_thread_attach(domain);
        IntPtr asm = p_domain_assembly_open(domain, asmName);
        if (asm == IntPtr.Zero) return IntPtr.Zero;
        return p_assembly_get_image(asm);
    }

    static int BoxedInt(IntPtr method, IntPtr obj)
    {
        IntPtr exc;
        IntPtr r = p_runtime_invoke(method, obj, null, out exc);
        if (exc != IntPtr.Zero || r == IntPtr.Zero) return 0;
        int* v = (int*)p_object_unbox(r);
        return v != null ? *v : 0;
    }

    static int ReadFileBytes(string path, out byte[] data)
    {
        data = null;
        if (!File.Exists(path)) return 0;
        byte[] d = File.ReadAllBytes(path);
        if (d.Length >= 3 && d[0] == 0xEF && d[1] == 0xBB && d[2] == 0xBF)
        {
            byte[] t = new byte[d.Length - 3];
            Buffer.BlockCopy(d, 3, t, 0, t.Length);
            d = t;
        }
        data = d;
        return d.Length;
    }

    // ---------------- cover ----------------
    static IntPtr BuildSpriteFromTex(Cover c)
    {
        if (c == null || c.tex == IntPtr.Zero) return IntPtr.Zero;
        int tw = BoxedInt(m_tex_getw, c.tex);
        int th = BoxedInt(m_tex_geth, c.tex);
        if (tw <= 0 || th <= 0) return IntPtr.Zero;
        float* rect = stackalloc float[4];
        rect[0] = 0f; rect[1] = 0f; rect[2] = tw; rect[3] = th;
        float* pivot = stackalloc float[2];
        pivot[0] = 0.5f; pivot[1] = 0.5f;
        IntPtr* sargs = stackalloc IntPtr[3];
        sargs[0] = c.tex; sargs[1] = (IntPtr)rect; sargs[2] = (IntPtr)pivot;
        IntPtr exc;
        IntPtr sprite = p_runtime_invoke(m_sprite_create3, IntPtr.Zero, sargs, out exc);
        if (exc != IntPtr.Zero || sprite == IntPtr.Zero) return IntPtr.Zero;
        p_gchandle_new(sprite, 0);
        c.sprite = sprite;
        return sprite;
    }

    static IntPtr BuildTextureFor(Cover c)
    {
        int len = ReadFileBytes(c.file, out byte[] bytes);
        if (len <= 0) { L("cover: cannot read file"); return IntPtr.Zero; }
        IntPtr arr = p_array_new(g_byte_class, (UIntPtr)bytes.Length);
        if (arr == IntPtr.Zero) { L("cover: array alloc failed"); return IntPtr.Zero; }
        Marshal.Copy(bytes, 0, arr + 0x20, bytes.Length);
        IntPtr tex = p_object_new(g_tex2d_class);
        if (tex == IntPtr.Zero) return IntPtr.Zero;
        int w = 2, h = 2;
        IntPtr* cargs = stackalloc IntPtr[2];
        cargs[0] = (IntPtr)(&w); cargs[1] = (IntPtr)(&h);
        IntPtr exc;
        p_runtime_invoke(m_tex_ctor2, tex, cargs, out exc);
        if (exc != IntPtr.Zero) { L("cover: Texture2D ctor failed"); return IntPtr.Zero; }
        byte mark = 0;
        IntPtr* largs = stackalloc IntPtr[3];
        largs[0] = tex; largs[1] = arr; largs[2] = (IntPtr)(&mark);
        var swc = Stopwatch.StartNew();
        p_runtime_invoke(m_loadimage, IntPtr.Zero, largs, out exc);
        if (exc != IntPtr.Zero) { L("cover: LoadImage failed"); return IntPtr.Zero; }
        L("timing: cover LoadImage " + swc.ElapsedMilliseconds + "ms " + c.file);
        int tw = BoxedInt(m_tex_getw, tex);
        int th = BoxedInt(m_tex_geth, tex);
        if (tw <= 0 || th <= 0) { L("cover: bad size " + tw + "x" + th); return IntPtr.Zero; }
        p_gchandle_new(tex, 0);
        c.tex = tex;
        L("cover: texture " + tw + "x" + th + " for " + c.file);
        return tex;
    }

    // ---------------- scanning ----------------
    sealed class ModSong { public string folder, dir, cover, audio; }

    static void ScanMods(List<ModSong> songs)
    {
        string root = Path.Combine(ExeDir(), "Mods", "LoveWMC", "songs");
        if (!Directory.Exists(root)) return;
        foreach (string dir in Directory.GetDirectories(root))
        {
            var s = new ModSong
            {
                folder = Path.GetFileName(dir),
                dir = dir
            };
            foreach (string cn in new[] { "bg.png", "bg.jpg", "cover.png", "cover.jpg" })
            {
                string cand = Path.Combine(dir, cn);
                if (File.Exists(cand)) { s.cover = cand; break; }
            }
            foreach (string an in new[] { "audio.wav", "audio.mp3", "audio.ogg", "audio.flac" })
            {
                string cand = Path.Combine(dir, an);
                if (File.Exists(cand)) { s.audio = cand; break; }
            }
            songs.Add(s);
        }
    }

    static void BuildEntries(List<ModSong> songs)
    {
        foreach (var song in songs)
        {
            for (int i = 1; i <= 10; i++)
            {
                string file = Path.Combine(song.dir, string.Format("data_{0:00}.txt", i));
                if (ReadFileBytes(file, out byte[] content) == 0) continue;
                string text = Encoding.UTF8.GetString(content);
                var e = new Entry();
                e.file = file;
                e.key = LowerAscii("musicgame/" + song.folder + "/data_" + i.ToString("00"));
                e.text = MakeString(text);
                e.fake = MakeFake();
                if (e.text == IntPtr.Zero || e.fake == IntPtr.Zero) continue;
                g_entries[e.key] = e;
                g_fake_map[e.fake] = e;
                L("chart " + e.key + " (" + content.Length + " bytes)");
            }
        }
    }

    static void BuildCovers(List<ModSong> songs)
    {
        foreach (var song in songs)
        {
            if (string.IsNullOrEmpty(song.cover)) continue;
            var c = new Cover { file = song.cover };
            string key = LowerAscii("musicgame/" + song.folder + "/bg");
            g_covers[key] = c;
            L("cover: registered " + key + " -> " + song.cover);
        }
    }

    static void BuildAudioSongs(List<ModSong> songs)
    {
        foreach (var song in songs)
        {
            if (string.IsNullOrEmpty(song.audio)) continue;
            var a = new AudioSong { file = song.audio };
            g_audio[LowerAscii(song.folder)] = a;
            L("audio: registered " + song.audio);
        }
    }

    static bool TextLooksLikeTable(IntPtr strObj)
    {
        if (strObj == IntPtr.Zero) return false;
        int len = *(int*)(strObj + 0x10);
        if (len < 9) return false;
        IntPtr p = strObj + 0x14;
        char[] want = { 'I', 'd', '\t', 'L', 'o', 'c', 'k', '\t' };
        for (int i = 0; i < want.Length; i++)
            if ((char)(*(ushort*)(p + i * 2)) != want[i]) return false;
        return true;
    }

    static void BuildTable(List<ModSong> songs)
    {
        IntPtr realTable = RawResourcesLoad("RhyhmMusic");
        string baseText = RawGetText(realTable);
        string outText = baseText;
        if (outText.Length > 0 && outText[outText.Length - 1] != '\n') outText += "\r\n";
        int id = 1000;
        foreach (var s in songs)
        {
            outText += id++ + "\t\t" + s.folder + "\t\t\t\r\n";
        }
        g_table_text = MakeString(outText);
        g_table_fake = MakeFake();
        if (realTable != IntPtr.Zero && g_table_text != IntPtr.Zero) g_real_text_map[realTable] = g_table_text;
        L("table " + outText.Length + " chars, " + songs.Count + " songs");
    }

    static IntPtr g_coreSystemMi;
    static bool g_fmodLoggedMissing;

    static void ResolveFmodApis()
    {
        if (p_create_sound != null && g_fmodSystem != IntPtr.Zero) return;
        if (p_create_sound == null)
        {
        IntPtr fmod = LoadLibraryA("fmodstudio.dll");
        if (fmod == IntPtr.Zero)
            fmod = LoadLibraryA(Path.Combine(ExeDir(), "LoveWMC_Data", "Plugins", "x86_64", "fmodstudio.dll"));
        if (fmod == IntPtr.Zero) { if (!g_fmodLoggedMissing) { g_fmodLoggedMissing = true; L("fmod: dll missing"); } return; }
        p_get_format = Hf<pfn_sys_get_format>(fmod, "FMOD5_System_GetSoftwareFormat");
        p_get_master = Hf<pfn_sys_get_master>(fmod, "FMOD5_System_GetMasterChannelGroup");
        p_group_clock = Hf<pfn_group_clock>(fmod, "FMOD5_ChannelGroup_GetDSPClock");
        p_create_sound = Hf<pfn_sys_create_sound>(fmod, "FMOD5_System_CreateSound");
        p_sound_length = Hf<pfn_sound_get_length>(fmod, "FMOD5_Sound_GetLength");
        p_play_sound = Hf<pfn_sys_play_sound>(fmod, "FMOD5_System_PlaySound");
        p_set_delay = Hf<pfn_channel_set_delay>(fmod, "FMOD5_Channel_SetDelay");
        p_set_paused = Hf<pfn_channel_set_paused>(fmod, "FMOD5_Channel_SetPaused");
        p_channel_stop = Hf<pfn_channel_stop>(fmod, "FMOD5_Channel_Stop");
        p_channel_playing = Hf<pfn_channel_is_playing>(fmod, "FMOD5_Channel_IsPlaying");
        p_channel_setpos = Hf<pfn_channel_set_pos>(fmod, "FMOD5_Channel_SetPosition");
        p_studio_stop = Hf<pfn_studio_event_stop>(fmod, "FMOD_Studio_EventInstance_Stop");
        p_create_dsp = Hf<pfn_sys_create_dsp>(fmod, "FMOD5_System_CreateDSPByType");
        p_dsp_set_int = Hf<pfn_dsp_set_int>(fmod, "FMOD5_DSP_SetParameterInt");
        p_dsp_set_active = Hf<pfn_dsp_set_active>(fmod, "FMOD5_DSP_SetActive");
        p_channel_add_dsp = Hf<pfn_channel_add_dsp>(fmod, "FMOD5_Channel_AddDSP");
        p_dsp_get_param = Hf<pfn_dsp_get_param>(fmod, "FMOD5_DSP_GetParameterData");
        p_dsp_release = Hf<pfn_dsp_release>(fmod, "FMOD5_DSP_Release");
        p_vca_get_volume = Hf<pfn_vca_get_volume>(fmod, "FMOD_Studio_VCA_GetVolume");
        p_channel_setvol = Hf<pfn_channel_set_volume>(fmod, "FMOD5_Channel_SetVolume");
        if (p_create_sound == null) { L("fmod: exports missing"); return; }
        if (g_intptrClass == IntPtr.Zero) g_intptrClass = p_class_from_name(GetImage("mscorlib.dll"), "System", "IntPtr");
        } // end export load
        if (g_coreSystemMi == IntPtr.Zero)
        {
            IntPtr img = GetImage("FMODUnity.dll");
            if (img == IntPtr.Zero) { return; }
            IntPtr cls = p_class_from_name(img, "FMODUnity", "RuntimeManager");
            g_coreSystemMi = cls != IntPtr.Zero ? p_class_get_method_from_name(cls, "get_CoreSystem", 0) : IntPtr.Zero;
            if (g_coreSystemMi == IntPtr.Zero) { L("fmod: get_CoreSystem missing"); return; }
        }
        IntPtr exc;
        IntPtr boxed = p_runtime_invoke(g_coreSystemMi, IntPtr.Zero, null, out exc);
        if (exc != IntPtr.Zero || boxed == IntPtr.Zero) { return; }
        IntPtr raw = p_object_unbox(boxed);
        if (raw == IntPtr.Zero) { return; }
        g_fmodSystem = *(IntPtr*)raw;
        if (g_fmodSystem != IntPtr.Zero) L("fmod: system " + g_fmodSystem);
    }

    // ---------------- audio ----------------
    const double kAudioLead = 0.35;

    static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

    static float ReadVcaVolume(IntPtr audioMgr, int off)
    {
        if (audioMgr == IntPtr.Zero || off < 0 || p_vca_get_volume == null) return 1f;
        IntPtr vca = *(IntPtr*)(audioMgr + off);
        if (vca == IntPtr.Zero) return 1f;
        float vol = 1f, final = 1f;
        int r = p_vca_get_volume(vca, &vol, &final);
        if (r != 0) return 1f;
        return Clamp01(vol);
    }

    static float ReadMusicBaseVolume(IntPtr audioMgr)
    {
        return ReadVcaVolume(audioMgr, g_vcaMasterOff) * ReadVcaVolume(audioMgr, g_vcaMusicOff);
    }

    static void ApplyCustomVolume()
    {
        if (g_customChannel == IntPtr.Zero || p_channel_setvol == null) return;
        float baseVol = ReadMusicBaseVolume(g_lastAudioMgr);
        g_customBaseVol = baseVol;
        float v = baseVol * (g_customPreview ? g_customFade : 1f);
        p_channel_setvol(g_customChannel, v);
    }

    static double CallDspTime(IntPtr audioManager)
    {
        if (m_audio_dsptime == IntPtr.Zero || audioManager == IntPtr.Zero) return 0.0;
        IntPtr exc;
        IntPtr r = p_runtime_invoke(m_audio_dsptime, audioManager, null, out exc);
        if (exc != IntPtr.Zero || r == IntPtr.Zero) return 0.0;
        double* v = (double*)p_object_unbox(r);
        return v != null ? *v : 0.0;
    }

    static void StopCustomAudio()
    {
        if (g_fftDsp != IntPtr.Zero && p_dsp_release != null) { p_dsp_release(g_fftDsp); g_fftDsp = IntPtr.Zero; }
        if (g_customChannel != IntPtr.Zero && p_channel_stop != null) { p_channel_stop(g_customChannel); g_customChannel = IntPtr.Zero; }
        g_customSound = IntPtr.Zero;
        g_customActive = false;
        g_customPreview = false;
        g_customFade = 1f;
    }

    static string FolderFromAudioName(string nm)
    {
        int a = nm.IndexOf('/');
        int b = a < 0 ? -1 : nm.IndexOf('/', a + 1);
        if (a < 0 || b < 0) return "";
        return LowerAscii(nm.Substring(a + 1, b - a - 1));
    }

    static void StopGameMusic(IntPtr audioManager)
    {
        if (audioManager == IntPtr.Zero) return;
        IntPtr h = *(IntPtr*)(audioManager + 0x18);
        if (h == IntPtr.Zero) return;
        if (p_studio_stop != null) p_studio_stop(h, 0);
        if (g_stopSite.target == IntPtr.Zero) return;
        lock (g_cs)
        {
            UnpatchTarget(g_stopSite);
            ((delegate* unmanaged<IntPtr, IntPtr, void>)g_stopSite.target)(audioManager, g_mi_stop);
            PatchTarget(g_stopSite);
        }
    }

    static void PrefetchProc()
    {
        Thread.Sleep(300);
        if (g_fmodSystem == IntPtr.Zero) { L("prefetch: no fmod system"); return; }
        L("prefetch: system " + g_fmodSystem + ", " + g_audio.Count + " files");
        foreach (var kv in new List<KeyValuePair<string, AudioSong>>(g_audio))
        {
            string path = kv.Value.file;
            bool have;
            lock (g_cs) have = g_soundCache.ContainsKey(path);
            if (have) continue;
            long t0 = DateTime.UtcNow.Ticks;
            IntPtr snd = IntPtr.Zero;
            uint mode = 0x2 | 0x8 | 0x1;
            int r = -1;
            for (int attempt = 0; attempt < 100; attempt++)
            {
                r = p_create_sound(g_fmodSystem, path, mode, IntPtr.Zero, &snd);
                if (r == 0 && snd != IntPtr.Zero) break;
                snd = IntPtr.Zero;
                if (attempt == 0) L("prefetch: " + path + " ret=" + r + ", retrying");
                Thread.Sleep(100);
            }
            if (r == 0 && snd != IntPtr.Zero)
            {
                lock (g_cs) g_soundCache[path] = snd;
            }
            long ms = (DateTime.UtcNow.Ticks - t0) / 10000;
            L("prefetch: " + (r == 0 ? "ok" : "fail") + " (r=" + r + ") " + path + " in " + ms + "ms");
        }
    }

    static void StartPrefetch()
    {
        if (g_fmodSystem == IntPtr.Zero || p_create_sound == null) return;
        if (Interlocked.Exchange(ref g_prefetchStarted, 1) != 0) return;
        new Thread(PrefetchProc) { IsBackground = true }.Start();
        L("prefetch: started");
    }

    static bool StartCustomAudio(IntPtr audioManager, bool preview, string folder)
    {
        var swAudio = Stopwatch.StartNew();
        ResolveFmodApis();
        if (g_fmodSystem == IntPtr.Zero || p_create_sound == null) { L("audio: fmod unavailable"); return false; }
        if (!g_audio.TryGetValue(folder, out AudioSong song)) return false;
        StartPrefetch();
        if (g_customActive) StopCustomAudio();
        StopGameMusic(audioManager);
        string path = song.file;
        uint mode = 0x2 | 0x8 | 0x1;
        IntPtr sound = IntPtr.Zero;
        IntPtr cachedSound;
        bool cached;
        lock (g_cs) { cached = g_soundCache.TryGetValue(path, out cachedSound); if (!cached) cachedSound = IntPtr.Zero; }
        if (cached)
        {
            sound = cachedSound;
        }
        else
        {
            var swOpen = Stopwatch.StartNew();
            int r = p_create_sound(g_fmodSystem, path, mode, IntPtr.Zero, &sound);
            if (r != 0 || sound == IntPtr.Zero) { L("audio: createSound=" + r); return false; }
            L("timing: createSound " + swOpen.ElapsedMilliseconds + "ms " + path);
            lock (g_cs) g_soundCache[path] = sound;
        }
        int rate = 48000, spk = 0, raw2 = 0;
        if (p_get_format != null) p_get_format(g_fmodSystem, &rate, &spk, &raw2);
        IntPtr group = IntPtr.Zero;
        if (p_get_master != null) p_get_master(g_fmodSystem, &group);
        ulong hi = 0, lo = 0;
        if (p_group_clock != null && group != IntPtr.Zero) p_group_clock(group, &hi, &lo);
        ulong startClock = lo + (ulong)(kAudioLead * rate);
        IntPtr chan = IntPtr.Zero;
        int pr = p_play_sound(g_fmodSystem, sound, IntPtr.Zero, 1, &chan);
        if (pr != 0 || chan == IntPtr.Zero) { L("audio: playSound=" + pr); return false; }
        g_customPreview = preview;
        g_lastAudioMgr = audioManager;
        g_customFade = preview ? 0f : 1f;
        g_customBaseVol = ReadMusicBaseVolume(audioManager);
        if (p_channel_setvol != null)
            p_channel_setvol(chan, g_customBaseVol * (preview ? 0f : 1f));
        if (!preview)
        {
            if (p_set_delay != null) p_set_delay(chan, startClock, 0, 1);
        }
        if (p_set_paused != null) p_set_paused(chan, 0);
        uint ms = 0;
        if (p_sound_length != null) p_sound_length(sound, &ms, 1);
        double t0 = CallDspTime(audioManager);
        g_customSound = sound;
        g_customChannel = chan;
        g_customStartDsp = t0 + kAudioLead;
        g_customLength = (float)(ms / 1000.0);
        g_customActive = true;
        if (!preview)
            L("audio: playing " + path + " at clock " + startClock + " (t0 " + t0.ToString("F3") + ", len " + g_customLength.ToString("F2") + "s, baseVol " + g_customBaseVol.ToString("F3") + ", total " + swAudio.ElapsedMilliseconds + "ms)");
        else
            L("audio: preview start " + path + " (len " + g_customLength.ToString("F2") + "s, baseVol " + g_customBaseVol.ToString("F3") + ")");
        return true;
    }

    // ---------------- init ----------------
    static void ResolveIl2cpp()
    {
        _ga = LoadLibraryA("GameAssembly.dll");
        if (_ga == IntPtr.Zero) throw new Exception("GameAssembly.dll not loaded");
        p_domain_get = H<fn_domain_get>("il2cpp_domain_get");
        p_thread_attach = H<fn_thread_attach>("il2cpp_thread_attach");
        p_domain_assembly_open = H<fn_domain_assembly_open>("il2cpp_domain_assembly_open");
        p_assembly_get_image = H<fn_assembly_get_image>("il2cpp_assembly_get_image");
        p_class_from_name = H<fn_class_from_name>("il2cpp_class_from_name");
        p_class_get_method_from_name = H<fn_class_get_method_from_name>("il2cpp_class_get_method_from_name");
        p_class_get_field_from_name = H<fn_class_get_field_from_name>("il2cpp_class_get_field_from_name");
        p_field_get_offset = H<fn_field_get_offset>("il2cpp_field_get_offset");
        p_class_get_type = H<fn_class_get_type>("il2cpp_class_get_type");
        p_type_get_object = H<fn_type_get_object>("il2cpp_type_get_object");
        p_string_new_utf16 = H<fn_string_new_utf16>("il2cpp_string_new_utf16");
        p_object_new = H<fn_object_new>("il2cpp_object_new");
        p_gchandle_new = H<fn_gchandle_new>("il2cpp_gchandle_new");
        p_runtime_invoke = H<fn_runtime_invoke>("il2cpp_runtime_invoke");
        p_array_new = H<fn_array_new>("il2cpp_array_new");
        p_object_unbox = H<fn_object_unbox>("il2cpp_object_unbox");
    }

    static int FieldOffset(IntPtr img, string ns, string cls, string field)
    {
        IntPtr c = p_class_from_name(img, ns, cls);
        if (c == IntPtr.Zero) return -1;
        IntPtr f = p_class_get_field_from_name(c, field);
        if (f == IntPtr.Zero) return -1;
        return (int)p_field_get_offset(f);
    }

    static bool InitializeMod()
    {
        var swAll = Stopwatch.StartNew();
        long swLast = 0;
        void Lap(string tag) { L("timing: " + tag + " " + (swAll.ElapsedMilliseconds - swLast) + "ms"); swLast = swAll.ElapsedMilliseconds; }
        IntPtr domain = p_domain_get();
        if (domain == IntPtr.Zero) { L("init: no domain"); AddFailure("il2cpp domain missing"); return false; }
        p_thread_attach(domain);

        IntPtr coreImg = GetImage("UnityEngine.CoreModule.dll");
        if (coreImg == IntPtr.Zero) { L("init: no CoreModule image"); AddFailure("UnityEngine.CoreModule.dll image missing"); return false; }
        g_textasset_class = p_class_from_name(coreImg, "UnityEngine", "TextAsset");
        IntPtr resourcesClass = p_class_from_name(coreImg, "UnityEngine", "Resources");
        if (g_textasset_class == IntPtr.Zero || resourcesClass == IntPtr.Zero) { L("init: engine classes missing"); AddFailure("TextAsset/Resources class missing"); return false; }

        g_texasset_get_text_mi = p_class_get_method_from_name(g_textasset_class, "get_text", 0);
        g_resources_load_mi = p_class_get_method_from_name(resourcesClass, "Load", 2);
        if (g_texasset_get_text_mi == IntPtr.Zero || g_resources_load_mi == IntPtr.Zero) { L("init: methods missing"); AddFailure("Resources.Load/get_text method missing"); return false; }
        g_type_textasset_obj = p_type_get_object(p_class_get_type(g_textasset_class));

        g_byte_class = p_class_from_name(GetImage("mscorlib.dll"), "System", "Byte");
        g_tex2d_class = p_class_from_name(coreImg, "UnityEngine", "Texture2D");
        g_tex_base_class = p_class_from_name(coreImg, "UnityEngine", "Texture");
        g_sprite_class = p_class_from_name(coreImg, "UnityEngine", "Sprite");
        IntPtr imgConvImg = GetImage("UnityEngine.ImageConversionModule.dll");
        IntPtr imgConv = imgConvImg != IntPtr.Zero ? p_class_from_name(imgConvImg, "UnityEngine", "ImageConversion") : IntPtr.Zero;
        if (g_byte_class != IntPtr.Zero && g_tex2d_class != IntPtr.Zero && g_tex_base_class != IntPtr.Zero &&
            g_sprite_class != IntPtr.Zero && imgConv != IntPtr.Zero)
        {
            m_tex_ctor2 = p_class_get_method_from_name(g_tex2d_class, ".ctor", 2);
            m_loadimage = p_class_get_method_from_name(imgConv, "LoadImage", 3);
            m_sprite_create3 = p_class_get_method_from_name(g_sprite_class, "Create", 3);
            m_tex_getw = p_class_get_method_from_name(g_tex_base_class, "get_width", 0);
            m_tex_geth = p_class_get_method_from_name(g_tex_base_class, "get_height", 0);
        }
        L("cover apis: " + m_tex_ctor2 + " " + m_loadimage + " " + m_sprite_create3);
        if (g_byte_class == IntPtr.Zero || g_tex2d_class == IntPtr.Zero || g_tex_base_class == IntPtr.Zero ||
            g_sprite_class == IntPtr.Zero || imgConv == IntPtr.Zero ||
            m_tex_ctor2 == IntPtr.Zero || m_loadimage == IntPtr.Zero || m_sprite_create3 == IntPtr.Zero ||
            m_tex_getw == IntPtr.Zero || m_tex_geth == IntPtr.Zero)
            AddFailure("cover sprite APIs missing");
        Lap("engine");

        // field offsets, resolved from metadata (survive updates)
        IntPtr csImg = GetImage("Assembly-CSharp.dll");
        g_rgmOff = FieldOffset(csImg, "", "RhythmGameManager", "autoPlayTestMode");
        g_audioMgrBgmOff = FieldOffset(csImg, "", "AudioManager", "bgmInstance");
        g_vcaMasterOff = FieldOffset(csImg, "", "AudioManager", "vcaMaster");
        g_vcaMusicOff = FieldOffset(csImg, "", "AudioManager", "vcaMusicBGM");
        L("fields: autoPlayTestMode=" + g_rgmOff.ToString("X") + " bgmInstance=" + g_audioMgrBgmOff.ToString("X") + " vcaMaster=" + g_vcaMasterOff + " vcaMusicBGM=" + g_vcaMusicOff);
        if (g_rgmOff < 0) AddFailure("RhythmGameManager.autoPlayTestMode field missing");
        if (g_audioMgrBgmOff < 0) AddFailure("AudioManager.bgmInstance field missing");

        m_audio_dsptime = ResolveAudioManagerMethod("get_DspTime", 0);
        g_mi_stop = ResolveAudioManagerMethod("StopMusicBGM", 0);
        if (m_audio_dsptime == IntPtr.Zero) AddFailure("AudioManager.get_DspTime missing");
        if (g_mi_stop == IntPtr.Zero) AddFailure("AudioManager.StopMusicBGM missing");
        Lap("fields+audio");

        IntPtr donor = IntPtr.Zero;
        string[] donors = { "MusicGame/song_01/data_01", "musicgame/song_01/data_01",
                            "MusicGame/song_test/data_01", "MusicGame/song_02/data_01" };
        foreach (string d in donors)
        {
            donor = RawResourcesLoad(d);
            if (donor != IntPtr.Zero) { L("init: donor " + d); break; }
        }
        if (donor == IntPtr.Zero) { L("init: no donor TextAsset"); AddFailure("donor TextAsset (song_01/data_01) missing"); return false; }
        g_donor_cached_ptr = *(IntPtr*)(donor + 0x10);
        Lap("donor");

        var songs = new List<ModSong>();
        ScanMods(songs);
        L("init: " + songs.Count + " mod songs");
        Lap("scan");
        BuildEntries(songs);
        Lap("entries");
        BuildCovers(songs);
        BuildAudioSongs(songs);
        Lap("covers+audio");
        BuildTable(songs);
        Lap("table");
        InstallAudioHooks();
        Lap("hooks");
        L("init: complete total=" + swAll.ElapsedMilliseconds + "ms");
        return true;
    }

    static IntPtr ResolveAudioManagerMethod(string name, int argc)
    {
        IntPtr img = GetImage("Assembly-CSharp.dll");
        if (img == IntPtr.Zero) return IntPtr.Zero;
        IntPtr cls = p_class_from_name(img, "", "AudioManager");
        if (cls == IntPtr.Zero) return IntPtr.Zero;
        return p_class_get_method_from_name(cls, name, argc);
    }

    static void InstallAudioHooks()
    {
        IntPtr detourCommon = (IntPtr)(delegate* unmanaged<ulong*, int, IntPtr>)&DetourCommon;
        IntPtr detourDouble = (IntPtr)(delegate* unmanaged<ulong*, int, double>)&DetourDouble;
        IntPtr detourFloat = (IntPtr)(delegate* unmanaged<ulong*, int, float>)&DetourFloat;

        void Hook(string name, int argc, PatchSite site, IntPtr detour, int id)
        {
            IntPtr mi = ResolveAudioManagerMethod(name, argc);
            if (mi == IntPtr.Zero) { L("audio hook: " + name + " not found"); AddFailure("AudioManager." + name + " missing"); return; }
            IntPtr target = *(IntPtr*)mi;
            if (target == IntPtr.Zero) { L("audio hook: " + name + " has no code pointer"); AddFailure("AudioManager." + name + " has no code pointer"); return; }
            if (InstallSite(site, target, detour, id)) L("audio hook: patched " + name);
        }

        Hook("PlayMusicBGMScheduled", 2, g_playSchedSite, detourCommon, HOOK_PLAY_SCHED);
        Hook("PlayMusicDataBGMScheduled", 2, g_playDataSchedSite, detourCommon, HOOK_PLAY_DATA_SCHED);
        Hook("PlayMusicDataBGM", 2, g_playDataBgmSite, detourCommon, HOOK_PLAYDATA);
        Hook("PlayMusicBGM", 2, g_playBgmSite, detourCommon, HOOK_PLAYBGM);
        Hook("IsMusicBGMPlaying", 0, g_playingSite, detourCommon, HOOK_PLAYING);
        Hook("TryGetMusicBGMStartTime", 1, g_startSite, detourCommon, HOOK_STARTTIME);
        Hook("StopMusicBGM", 0, g_stopSite, detourCommon, HOOK_STOP);
        Hook("PauseMusicBGM", 1, g_pauseSite, detourCommon, HOOK_PAUSE);
        Hook("SeekMusicBGM", 1, g_seekSite, detourCommon, HOOK_SEEK);
        Hook("GetMusicBGMLength", 0, g_lenSite, detourFloat, HOOK_BGMLEN);
        Hook("SetMusicBGMVolume", 1, g_setMusicVolSite, detourCommon, HOOK_SET_MUSIC_VOL);

        IntPtr csImg = GetImage("Assembly-CSharp.dll");
        if (csImg != IntPtr.Zero)
        {
            IntPtr cls = p_class_from_name(csImg, "", "RhythmGameManager");
            IntPtr mi = cls != IntPtr.Zero ? p_class_get_method_from_name(cls, "Update", 0) : IntPtr.Zero;
            if (mi != IntPtr.Zero && *(IntPtr*)mi != IntPtr.Zero)
            {
                if (InstallSite(g_rgmSite, *(IntPtr*)mi, detourCommon, HOOK_RGM)) L("autoplay hook: patched RGM.Update");
            }
            else { L("autoplay hook: RGM.Update not found"); AddFailure("RhythmGameManager.Update missing"); }

            cls = p_class_from_name(csImg, "", "DynamicAudioVisualizer");
            mi = cls != IntPtr.Zero ? p_class_get_method_from_name(cls, "GetSpectrumData", 1) : IntPtr.Zero;
            if (mi != IntPtr.Zero && *(IntPtr*)mi != IntPtr.Zero)
            {
                if (InstallSite(g_visSite, *(IntPtr*)mi, detourCommon, HOOK_VIS)) L("audio hook: patched GetSpectrumData");
            }
            else { L("audio hook: GetSpectrumData not found"); AddFailure("DynamicAudioVisualizer.GetSpectrumData missing"); }

            cls = p_class_from_name(csImg, "", "SettingManager");
            if (cls != IntPtr.Zero)
            {
                mi = p_class_get_method_from_name(cls, "InitializeMusicGamePanel", 0);
                if (mi != IntPtr.Zero && *(IntPtr*)mi != IntPtr.Zero)
                {
                    if (InstallSite(g_settingInitSite, *(IntPtr*)mi, detourCommon, HOOK_SETTINGS_INIT)) L("settings hook: patched InitializeMusicGamePanel");
                }
                else { L("settings hook: InitializeMusicGamePanel not found"); AddFailure("SettingManager.InitializeMusicGamePanel missing"); }
                mi = p_class_get_method_from_name(cls, "ShowMusicGameSettings", 0);
                if (mi != IntPtr.Zero && *(IntPtr*)mi != IntPtr.Zero)
                {
                    if (InstallSite(g_showMusicSite, *(IntPtr*)mi, detourCommon, HOOK_SHOW_MUSIC)) L("settings hook: patched ShowMusicGameSettings");
                }
                else { L("settings hook: ShowMusicGameSettings not found"); AddFailure("SettingManager.ShowMusicGameSettings missing"); }
            }
            IntPtr uiImg = GetImage("UnityEngine.UI.dll");
            IntPtr toggleCls = uiImg != IntPtr.Zero ? p_class_from_name(uiImg, "UnityEngine.UI", "Toggle") : IntPtr.Zero;
            if (toggleCls != IntPtr.Zero)
            {
                IntPtr miToggle = p_class_get_method_from_name(toggleCls, "Set", 2);
                if (miToggle != IntPtr.Zero && *(IntPtr*)miToggle != IntPtr.Zero)
                {
                    if (InstallSite(g_toggleSetSite, *(IntPtr*)miToggle, detourCommon, HOOK_TOGGLE_SET)) L("settings hook: patched Toggle.Set");
                }
                else { L("settings hook: Toggle.Set not found"); AddFailure("UnityEngine.UI.Toggle.Set missing"); }
            }
        }
    }

    // ---------------- settings UI ----------------
    static IntPtr Invoke(MethodInfoCompat mi, IntPtr obj, IntPtr[] args)
    {
        if (mi.ptr == IntPtr.Zero) return IntPtr.Zero;
        IntPtr* argv = stackalloc IntPtr[8];
        if (args != null) for (int i = 0; i < args.Length && i < 8; i++) argv[i] = args[i];
        IntPtr exc;
        return p_runtime_invoke(mi.ptr, obj, args == null ? null : argv, out exc);
    }

    // tiny wrapper so the signature reads clearly at call sites
    struct MethodInfoCompat { public IntPtr ptr; public MethodInfoCompat(IntPtr p) { ptr = p; } }

    static void ResolveSettingsUiApis()
    {
        if (m_instantiate2 != IntPtr.Zero) return;
        IntPtr core = GetImage("UnityEngine.CoreModule.dll");
        IntPtr ui = GetImage("UnityEngine.UI.dll");
        IntPtr objectCls = p_class_from_name(core, "UnityEngine", "Object");
        IntPtr goCls = p_class_from_name(core, "UnityEngine", "GameObject");
        IntPtr compCls = p_class_from_name(core, "UnityEngine", "Component");
        IntPtr trCls = p_class_from_name(core, "UnityEngine", "Transform");
        g_textClass = p_class_from_name(ui, "UnityEngine.UI", "Text");
        g_toggleClass = p_class_from_name(ui, "UnityEngine.UI", "Toggle");
        m_instantiate2 = p_class_get_method_from_name(objectCls, "Instantiate", 2);
        m_get_component = p_class_get_method_from_name(goCls, "GetComponent", 1);
        m_text_set_text = p_class_get_method_from_name(g_textClass, "set_text", 1);
        m_toggle_set_isOn = p_class_get_method_from_name(g_toggleClass, "set_isOn", 1);
        m_toggle_get_isOn = p_class_get_method_from_name(g_toggleClass, "get_isOn", 0);
        m_transform_set_last = p_class_get_method_from_name(trCls, "SetAsLastSibling", 0);
        m_transform_get_parent = p_class_get_method_from_name(trCls, "get_parent", 0);
        m_transform_get_child = p_class_get_method_from_name(trCls, "GetChild", 1);
        m_transform_child_count = p_class_get_method_from_name(trCls, "get_childCount", 0);
        m_transform_set_position = p_class_get_method_from_name(trCls, "set_position", 1);
        IntPtr rectCls = p_class_from_name(core, "UnityEngine", "RectTransform");
        m_rect_set_size = p_class_get_method_from_name(rectCls, "set_sizeDelta", 1);
        m_component_get_go = p_class_get_method_from_name(compCls, "get_gameObject", 0);
        m_component_get_transform = p_class_get_method_from_name(compCls, "get_transform", 0);
        IntPtr fi = p_class_get_field_from_name(g_toggleClass, "m_IsOn");
        if (fi != IntPtr.Zero) g_toggleIsOnOff = (int)p_field_get_offset(fi);
    }

    static IntPtr Call(IntPtr mi, IntPtr obj, IntPtr[] args)
    {
        return Invoke(new MethodInfoCompat(mi), obj, args);
    }

    static IntPtr MakeStringObj(string s) => MakeString(s);

    static void InjectAutoplayToggle(IntPtr settingManager)
    {
        if (g_uiInjected || settingManager == IntPtr.Zero) return;
        ResolveSettingsUiApis();
        if (m_instantiate2 == IntPtr.Zero || m_get_component == IntPtr.Zero || g_textClass == IntPtr.Zero || g_toggleClass == IntPtr.Zero)
        {
            L("settings ui: apis missing");
            return;
        }
        IntPtr cs = GetImage("Assembly-CSharp.dll");
        IntPtr smCls = p_class_from_name(cs, "", "SettingManager");
        if (g_smSkipToggleOff < 0) g_smSkipToggleOff = FieldOffset(cs, "", "SettingManager", "skipModeToggle");
        if (g_smMusicGameGroupOff < 0) g_smMusicGameGroupOff = FieldOffset(cs, "", "SettingManager", "muaicGameGroup");
        if (g_smSkipToggleOff < 0 || g_smMusicGameGroupOff < 0) { L("settings ui: fields missing"); return; }

        IntPtr skipToggle = *(IntPtr*)(settingManager + g_smSkipToggleOff);
        IntPtr mgGo = *(IntPtr*)(settingManager + g_smMusicGameGroupOff);
        if (skipToggle == IntPtr.Zero || mgGo == IntPtr.Zero) { L("settings ui: template/group missing"); return; }

        IntPtr skipToggleGo = Call(m_component_get_go, skipToggle, null);
        IntPtr skipToggleTr = Call(m_component_get_transform, skipToggle, null);
        IntPtr textGroupTr = Call(m_transform_get_parent, skipToggleTr, null);
        if (skipToggleGo == IntPtr.Zero || textGroupTr == IntPtr.Zero) { L("settings ui: template transform missing"); return; }
        // SkipText is the first child of TextGroup (the label cell of the skip row)
        int childIdx = 0;
        IntPtr skipTextTr = Call(m_transform_get_child, textGroupTr, new[] { (IntPtr)(&childIdx) });
        IntPtr skipTextGo = skipTextTr != IntPtr.Zero ? Call(m_component_get_go, skipTextTr, null) : IntPtr.Zero;

        IntPtr core = GetImage("UnityEngine.CoreModule.dll");
        IntPtr goCls = p_class_from_name(core, "UnityEngine", "GameObject");
        IntPtr mGoGetTransform = p_class_get_method_from_name(goCls, "get_transform", 0);
        IntPtr mgTr = Call(mGoGetTransform, mgGo, null);
        if (mgTr == IntPtr.Zero) { L("settings ui: group transform missing"); return; }

        // clone label and toggle under MusicGameGroup
        IntPtr textTypeObj = p_type_get_object(p_class_get_type(g_textClass));
        IntPtr labelGo = IntPtr.Zero, toggleGo = IntPtr.Zero;
        if (skipTextGo != IntPtr.Zero)
            labelGo = Call(m_instantiate2, IntPtr.Zero, new[] { skipTextGo, mgTr });
        toggleGo = Call(m_instantiate2, IntPtr.Zero, new[] { skipToggleGo, mgTr });
        if (toggleGo == IntPtr.Zero) { L("settings ui: clone failed"); return; }
        DisableGameComponents(labelGo, "label");
        DisableGameComponents(toggleGo, "toggle");

        // label text
        if (labelGo != IntPtr.Zero)
        {
            IntPtr textComp = Call(m_get_component, labelGo, new[] { textTypeObj });
                if (textComp != IntPtr.Zero && m_text_set_text != IntPtr.Zero)
            {
                IntPtr str = MakeStringObj("自动演奏");
                Call(m_text_set_text, textComp, new[] { str });
                g_uiText = textComp;
                    }
            IntPtr labelTr = Call(mGoGetTransform, labelGo, null);
            if (labelTr != IntPtr.Zero) Call(m_transform_set_last, labelTr, null);
        }

        // toggle state sync
        IntPtr toggleTr = Call(mGoGetTransform, toggleGo, null);
        if (toggleTr != IntPtr.Zero) Call(m_transform_set_last, toggleTr, null);
        IntPtr toggleTypeObj = p_type_get_object(p_class_get_type(g_toggleClass));
        IntPtr toggleComp = Call(m_get_component, toggleGo, new[] { toggleTypeObj });
        if (toggleComp == IntPtr.Zero) { L("settings ui: toggle component missing"); return; }

        // manual placement: the group's GridLayoutGroup is disabled, rows are hand-placed.
        // label is right-aligned with the left-column labels, toggle matches the right-column widget width (250)
        SetWorldPos(labelGo, -5.86f, -2.88f, 90f);
        if (toggleTr != IntPtr.Zero && m_rect_set_size != IntPtr.Zero)
        {
            float* sd = stackalloc float[2];
            sd[0] = 250f; sd[1] = 55f;
            Call(m_rect_set_size, toggleTr, new[] { (IntPtr)sd });
        }
        SetWorldPos(toggleGo, -4.49f, -2.66f, 90f);

        // the toggle's own label child shows the state text
        try
        {
            if (toggleTr != IntPtr.Zero && m_transform_get_child != IntPtr.Zero)
            {
                IntPtr tcRaw = Call(m_transform_child_count, toggleTr, null);
                int tc = 0;
                if (tcRaw != IntPtr.Zero) tc = *(int*)p_object_unbox(tcRaw);
                IntPtr lblTr = IntPtr.Zero;
                for (int ci = 0; ci < tc; ci++)
                {
                    int idx = ci;
                    IntPtr c = Call(m_transform_get_child, toggleTr, new[] { (IntPtr)(&idx) });
                    if (c == IntPtr.Zero) continue;
                    IntPtr cgo = Call(m_component_get_go, c, null);
                    string nm = "";
                    try
                    {
                        IntPtr objCls = p_class_from_name(GetImage("UnityEngine.CoreModule.dll"), "UnityEngine", "Object");
                        IntPtr miGetName = p_class_get_method_from_name(objCls, "get_name", 0);
                        IntPtr excN;
                        IntPtr nr = p_runtime_invoke(miGetName, cgo, null, out excN);
                        if (excN == IntPtr.Zero) nm = Il2CppStringToUtf8(nr);
                    }
                    catch { }
                    if (nm == "Label") { lblTr = c; break; }
                }
                if (lblTr != IntPtr.Zero)
                {
                    IntPtr lblGo = Call(m_component_get_go, lblTr, null);
                    IntPtr lblText = Call(m_get_component, lblGo, new[] { textTypeObj });
                    if (lblText != IntPtr.Zero) g_uiToggleLabelText = lblText;
                }
            }
        }
        catch { }

        bool on = File.Exists(Path.Combine(ExeDir(), "Mods", "LoveWMC", "autoplay_all.txt"));
        if (g_uiToggleLabelText != IntPtr.Zero && m_text_set_text != IntPtr.Zero)
            Call(m_text_set_text, g_uiToggleLabelText, new[] { MakeStringObj(on ? "开启" : "关闭") });
        if (m_toggle_set_isOn != IntPtr.Zero)
        {
            byte b = (byte)(on ? 1 : 0);
            Call(m_toggle_set_isOn, toggleComp, new[] { (IntPtr)(&b) });
        }
        g_uiToggle = toggleComp;
        g_uiToggleState = on;
        g_uiInjected = true;
        L("settings ui: autoplay toggle injected (on=" + (on ? 1 : 0) + ")");
    }

    static void DisableGameComponents(IntPtr go, string tag)
    {
        if (go == IntPtr.Zero) return;
        IntPtr cs = GetImage("Assembly-CSharp.dll");
        IntPtr core = GetImage("UnityEngine.CoreModule.dll");
        IntPtr behCls = p_class_from_name(core, "UnityEngine", "Behaviour");
        if (cs == IntPtr.Zero || behCls == IntPtr.Zero) return;
        IntPtr miSetEnabled = p_class_get_method_from_name(behCls, "set_enabled", 1);
        foreach (string cname in new[] { "LocalizedText", "LocalizedTMPText", "LocalizationTextSwap", "LocalizedTableText" })
        {
            IntPtr c = p_class_from_name(cs, "", cname);
            if (c == IntPtr.Zero) continue;
            IntPtr typeObj = p_type_get_object(p_class_get_type(c));
            IntPtr comp = Call(m_get_component, go, new[] { typeObj });
            if (comp == IntPtr.Zero) continue;
            if (miSetEnabled != IntPtr.Zero)
            {
                byte b = 0;
                Call(miSetEnabled, comp, new[] { (IntPtr)(&b) });
                L("settings ui: disabled " + cname + " on " + tag);
            }
        }
    }

    static void SetWorldPos(IntPtr go, float x, float y, float z)
    {
        if (go == IntPtr.Zero || m_transform_set_position == IntPtr.Zero) return;
        IntPtr core = GetImage("UnityEngine.CoreModule.dll");
        IntPtr goCls = p_class_from_name(core, "UnityEngine", "GameObject");
        IntPtr miGoTr = p_class_get_method_from_name(goCls, "get_transform", 0);
        IntPtr tr = Call(miGoTr, go, null);
        if (tr == IntPtr.Zero) return;
        float* v = stackalloc float[3];
        v[0] = x; v[1] = y; v[2] = z;
        Call(m_transform_set_position, tr, new[] { (IntPtr)v });
    }

    static bool ReadToggleOn()
    {
        if (g_uiToggle == IntPtr.Zero) return false;
        if (g_toggleIsOnOff >= 0) return *(byte*)(g_uiToggle + g_toggleIsOnOff) != 0;
        if (m_toggle_get_isOn == IntPtr.Zero) return false;
        IntPtr exc;
        IntPtr r = p_runtime_invoke(m_toggle_get_isOn, g_uiToggle, null, out exc);
        if (exc != IntPtr.Zero || r == IntPtr.Zero) return false;
        return *(byte*)p_object_unbox(r) != 0;
    }

    static void ApplyToggleStateFromToggle()
    {
        if (!g_uiInjected || g_uiToggle == IntPtr.Zero) return;
        bool on = ReadToggleOn();
        string toggleLabel = on ? "开启" : "关闭";
        if (g_uiToggleLabelText != IntPtr.Zero && toggleLabel != g_uiToggleLabel && m_text_set_text != IntPtr.Zero)
        {
            g_uiToggleLabel = toggleLabel;
            Call(m_text_set_text, g_uiToggleLabelText, new[] { MakeStringObj(toggleLabel) });
        }
        if (on == g_uiToggleState) return;
        g_uiToggleState = on;
        string marker = Path.Combine(ExeDir(), "Mods", "LoveWMC", "autoplay_all.txt");
        try
        {
            if (on) File.WriteAllText(marker, "");
            else if (File.Exists(marker)) File.Delete(marker);
        }
        catch (Exception e) { L("settings ui: marker write failed: " + e.Message); }
        g_autoChecked = false;
        g_autoEnabled = false;
        g_autoLast = -1;
        L("settings ui: autoplay -> " + (on ? 1 : 0));
    }

    static void RefreshInjectedUi()
    {
        if (!g_uiInjected) return;
        if (g_uiText != IntPtr.Zero && m_text_set_text != IntPtr.Zero)
        {
            Call(m_text_set_text, g_uiText, new[] { MakeStringObj(g_uiLabelText) });
        }
        bool on = File.Exists(Path.Combine(ExeDir(), "Mods", "LoveWMC", "autoplay_all.txt"));
        g_uiToggleState = on;
        g_uiToggleLabel = on ? "开启" : "关闭";
        if (g_uiToggleLabelText != IntPtr.Zero && m_text_set_text != IntPtr.Zero)
            Call(m_text_set_text, g_uiToggleLabelText, new[] { MakeStringObj(g_uiToggleLabel) });
        if (g_uiToggle != IntPtr.Zero && m_toggle_set_isOn != IntPtr.Zero)
        {
            byte b = (byte)(on ? 1 : 0);
            Call(m_toggle_set_isOn, g_uiToggle, new[] { (IntPtr)(&b) });
        }
    }

    const string kTestedGameAssemblySha256 = "0d739a57e30452e7fc12c8475475e41093e6b72db2121d806efddeaf5801c959";
    const string kTestedMetadataSha256 = "3380471d167d5c0beac00eb5d138c2fda9415c78619716052eb65ed73447780c";

    static string Sha256File(string path, out long size)
    {
        size = 0;
        try
        {
            if (!File.Exists(path)) return "";
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                size = fs.Length;
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
        }
        catch { return ""; }
    }

    static void CheckGameVersion()
    {
        string exe = ExeDir();
        string ga = Path.Combine(exe, "GameAssembly.dll");
        string meta = Path.Combine(exe, "LoveWMC_Data", "il2cpp_data", "Metadata", "global-metadata.dat");
        long gaSize, metaSize;
        string gaHash = Sha256File(ga, out gaSize);
        string metaHash = Sha256File(meta, out metaSize);
        L("game: GameAssembly.dll size=" + gaSize + " sha256=" + gaHash);
        L("game: global-metadata.dat size=" + metaSize + " sha256=" + metaHash);
        bool sameGa = gaHash == kTestedGameAssemblySha256;
        bool sameMeta = metaHash == kTestedMetadataSha256;
        if (sameGa && sameMeta)
        {
            L("game: matches tested build (Steam build 27314921, 2026-12-13)");
        }
        else
        {
            g_updateDetected = true;
            string msg = "游戏已更新（GameAssembly " + (sameGa ? "一致" : "已变化") +
                         "，global-metadata " + (sameMeta ? "一致" : "已变化") +
                         "）；模组按类名/方法名运行时解析，若功能异常请查看 mod.log";
            L("game: UPDATE DETECTED - " + msg);
            if (Log != null) Log.LogWarning(msg);
        }
    }

    // ---------------- boot ----------------
    internal static void Boot()
    {
        string exe = ExeDir();
        string modDir = Path.Combine(exe, "Mods", "LoveWMC");
        Directory.CreateDirectory(modDir);
        g_logPath = Path.Combine(modDir, "mod.log");
        try { File.Delete(g_logPath); } catch { }
        L("LoveWMC chart loader starting (BepInEx plugin)");

        try { ResolveIl2cpp(); } catch (Exception e) { L("boot: il2cpp resolve failed: " + e.Message); AddFailure("il2cpp exports missing: " + e.Message); try { CheckGameVersion(); } catch { } MaybeShowUpdateFailurePopup(); return; }
        try { CheckGameVersion(); } catch (Exception e) { L("game: version check failed: " + e.Message); }

        IntPtr coreImg = GetImage("UnityEngine.CoreModule.dll");
        IntPtr textasset = p_class_from_name(coreImg, "UnityEngine", "TextAsset");
        IntPtr resources = p_class_from_name(coreImg, "UnityEngine", "Resources");
        if (textasset == IntPtr.Zero || resources == IntPtr.Zero) { L("boot: engine classes missing"); AddFailure("TextAsset/Resources class missing"); MaybeShowUpdateFailurePopup(); return; }
        IntPtr getText = p_class_get_method_from_name(textasset, "get_text", 0);
        IntPtr load = p_class_get_method_from_name(resources, "Load", 2);
        if (getText == IntPtr.Zero || load == IntPtr.Zero) { L("boot: methods missing"); AddFailure("Resources.Load/get_text missing"); MaybeShowUpdateFailurePopup(); return; }
        IntPtr loadPtr = *(IntPtr*)load;
        IntPtr textPtr = *(IntPtr*)getText;
        if (loadPtr == IntPtr.Zero || textPtr == IntPtr.Zero) { L("boot: null code pointer"); AddFailure("Resources.Load/get_text has no code pointer"); MaybeShowUpdateFailurePopup(); return; }

        IntPtr detourCommon = (IntPtr)(delegate* unmanaged<ulong*, int, IntPtr>)&DetourCommon;
        bool okLoad = InstallSite(g_loadSite, loadPtr, detourCommon, HOOK_LOAD);
        bool okText = InstallSite(g_textSite, textPtr, detourCommon, HOOK_GETTEXT);
        if (okLoad && okText) L("install: patched " + loadPtr + " and " + textPtr);
        else AddFailure("Resources.Load/TextAsset.get_text hook install failed");

        // run the heavy init now, while the game is still on its startup screen,
        // so the first chart load does not pay for it
        Volatile.Write(ref g_initializing, 1);
        bool ok;
        lock (g_cs) { ok = InitializeMod(); }
        if (ok) Volatile.Write(ref g_initialized, 1);
        Volatile.Write(ref g_initializing, 0);
        if (ok)
        {
            new Thread(WarmThread) { IsBackground = true }.Start();
        }
        else
        {
            Volatile.Write(ref g_initFailed, 1);
            AddFailure("module init failed");
            UninstallSite(g_loadSite);
            UninstallSite(g_textSite);
            L("boot: init failed, hooks removed, game runs unmodified");
        }
        MaybeShowUpdateFailurePopup();
    }

    static void WarmThread()
    {
        try
        {
            IntPtr domain = p_domain_get();
            if (domain != IntPtr.Zero) p_thread_attach(domain);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 600 && g_fmodSystem == IntPtr.Zero; i++)
            {
                ResolveFmodApis();
                if (g_fmodSystem != IntPtr.Zero) break;
                Thread.Sleep(100);
            }
            if (g_fmodSystem != IntPtr.Zero)
            {
                L("warm: fmod ready after " + sw.ElapsedMilliseconds + "ms");
                StartPrefetch();
            }
            else L("warm: fmod never became available");
        }
        catch (Exception e) { L("warm exception: " + e); }
    }

    // ---------------- detours ----------------
    [UnmanagedCallersOnly]
    static IntPtr DetourCommon(ulong* regs, int id)
    {
        try { return Dispatch(regs, id); }
        catch (Exception e) { L("detour exception: " + e); return IntPtr.Zero; }
    }

    [UnmanagedCallersOnly]
    static double DetourDouble(ulong* regs, int id)
    {
        try
        {
            if (id == HOOK_DSP)
            {
                IntPtr self = (IntPtr)regs[5];
                IntPtr methodInfo = (IntPtr)regs[4];
                lock (g_cs)
                {
                    UnpatchTarget(g_dspSite);
                    double r = ((delegate* unmanaged<IntPtr, IntPtr, double>)g_dspSite.target)(self, methodInfo);
                    PatchTarget(g_dspSite);
                    return r;
                }
            }
            return 0.0;
        }
        catch (Exception e) { L("detour double exception: " + e); return 0.0; }
    }

    [UnmanagedCallersOnly]
    static float DetourFloat(ulong* regs, int id)
    {
        try
        {
            if (id == HOOK_BGMLEN)
            {
                if (g_customActive) return g_customLength;
                IntPtr self = (IntPtr)regs[5];
                IntPtr methodInfo = (IntPtr)regs[4];
                lock (g_cs)
                {
                    UnpatchTarget(g_lenSite);
                    float r = ((delegate* unmanaged<IntPtr, IntPtr, float>)g_lenSite.target)(self, methodInfo);
                    PatchTarget(g_lenSite);
                    return r;
                }
            }
            return 0.0f;
        }
        catch (Exception e) { L("detour float exception: " + e); return 0.0f; }
    }

    static IntPtr Dispatch(ulong* regs, int id)
    {
        bool busy = Volatile.Read(ref g_initializing) != 0;
        bool ready = Volatile.Read(ref g_initialized) != 0;
        if (!ready && !busy && Volatile.Read(ref g_initFailed) == 0)
        {
            if (Interlocked.CompareExchange(ref g_initializing, 1, 0) == 0)
            {
                bool ok;
                lock (g_cs) { ok = InitializeMod(); }
                if (ok) Volatile.Write(ref g_initialized, 1);
                else { Volatile.Write(ref g_initFailed, 1); AddFailure("module init failed"); }
                Volatile.Write(ref g_initializing, 0);
                if (!ok) MaybeShowUpdateFailurePopup();
                ready = Volatile.Read(ref g_initialized) != 0;
            }
        }

        if (id == HOOK_LOAD)
        {
            IntPtr pathObj = (IntPtr)regs[5];
            if (ready && pathObj != IntPtr.Zero)
            {
                string key = Il2CppStringToAsciiLower(pathObj);
                if (key.StartsWith("musicgame/"))
                {
                    int a = key.IndexOf('/');
                    int b = a < 0 ? -1 : key.IndexOf('/', a + 1);
                    if (a >= 0 && b >= 0 && string.CompareOrdinal(key, b + 1, "data_", 0, 5) == 0)
                    {
                        foreach (var kv in g_covers) { kv.Value.sprite = IntPtr.Zero; kv.Value.tex = IntPtr.Zero; }
                        string nf = key.Substring(a + 1, b - a - 1);
                        if (nf != g_currentFolder)
                        {
                            g_currentFolder = nf;
                            g_autoChecked = false;
                            g_autoEnabled = false;
                            g_autoLast = -1;
                        }
                    }
                }
                if (g_covers.TryGetValue(key, out Cover cover))
                {
                    IntPtr sprite = cover.sprite;
                    if (sprite == IntPtr.Zero)
                    {
                        if (cover.tex == IntPtr.Zero) cover.tex = BuildTextureFor(cover);
                        sprite = cover.tex != IntPtr.Zero ? BuildSpriteFromTex(cover) : IntPtr.Zero;
                    }
                    if (sprite != IntPtr.Zero) return sprite;
                }
                if (g_entries.TryGetValue(key, out Entry entry) && entry.fake != IntPtr.Zero)
                {
                    int a = key.IndexOf('/');
                    int b = a < 0 ? -1 : key.IndexOf('/', a + 1);
                    if (a >= 0 && b >= 0)
                    {
                        foreach (var kv in g_covers) { kv.Value.sprite = IntPtr.Zero; kv.Value.tex = IntPtr.Zero; }
                        string nf = key.Substring(a + 1, b - a - 1);
                        if (nf != g_currentFolder) { g_autoEnabled = false; g_autoChecked = false; g_autoLast = -1; }
                        g_currentFolder = nf;
                    }
                    return entry.fake;
                }
                if (key == "rhyhmusic" && g_table_fake != IntPtr.Zero)
                {
                    if (!g_tableLogged) { g_tableLogged = true; L("table: served merged table"); }
                    return g_table_fake;
                }
            }
            IntPtr arg0 = (IntPtr)regs[5];
            IntPtr arg1 = (IntPtr)regs[4];
            IntPtr methodInfo = (IntPtr)regs[3];
            lock (g_cs)
            {
                UnpatchTarget(g_loadSite);
                IntPtr r = ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr>)g_loadSite.target)(arg0, arg1, methodInfo);
                PatchTarget(g_loadSite);
                return r;
            }
        }

        if (id == HOOK_GETTEXT)
        {
            IntPtr self = (IntPtr)regs[5];
            if (ready && self != IntPtr.Zero)
            {
                if (g_real_text_map.TryGetValue(self, out IntPtr rt)) return rt;
                if (g_fake_map.TryGetValue(self, out Entry e) && e.text != IntPtr.Zero) return e.text;
                if (self == g_table_fake && g_table_text != IntPtr.Zero) return g_table_text;
            }
            IntPtr methodInfo = (IntPtr)regs[4];
            IntPtr r;
            lock (g_cs)
            {
                UnpatchTarget(g_textSite);
                r = ((delegate* unmanaged<IntPtr, IntPtr, IntPtr>)g_textSite.target)(self, methodInfo);
                PatchTarget(g_textSite);
            }
            if (ready && r != IntPtr.Zero && r != g_table_text && g_table_text != IntPtr.Zero && TextLooksLikeTable(r))
            {
                if (!g_tableMergedLogged) { g_tableMergedLogged = true; L("table: merged table served by content match"); }
                return g_table_text;
            }
            return r;
        }

        if (id == HOOK_PLAY_SCHED || id == HOOK_PLAY_DATA_SCHED)
        {
            PatchSite site = id == HOOK_PLAY_SCHED ? g_playSchedSite : g_playDataSchedSite;
            IntPtr audioMgr = (IntPtr)regs[5];
            if (g_currentFolder.Length > 0 && g_audio.ContainsKey(g_currentFolder))
            {
                if (StartCustomAudio(audioMgr, false, g_currentFolder)) return (IntPtr)1;
            }
            StopCustomAudio();
            IntPtr self = (IntPtr)regs[5];
            IntPtr name = (IntPtr)regs[4];
            byte flag = (byte)(regs[3] & 0xFF);
            IntPtr methodInfo = (IntPtr)regs[2];
            lock (g_cs)
            {
                UnpatchTarget(site);
                bool r = ((delegate* unmanaged<IntPtr, IntPtr, byte, IntPtr, byte>)site.target)(self, name, flag, methodInfo) != 0;
                PatchTarget(site);
                return (IntPtr)(r ? 1 : 0);
            }
        }

        if (id == HOOK_RGM)
        {
            IntPtr self = (IntPtr)regs[5];
            IntPtr methodInfo = (IntPtr)regs[4];
            if (self != IntPtr.Zero && !g_autoChecked)
            {
                g_autoChecked = true;
                string modDir = Path.Combine(ExeDir(), "Mods", "LoveWMC");
                bool globalOn = File.Exists(Path.Combine(modDir, "autoplay_all.txt"));
                bool perSong = g_currentFolder.Length > 0 && File.Exists(Path.Combine(modDir, "songs", g_currentFolder, "autoplay.txt"));
                g_autoEnabled = globalOn || perSong;
                int now = g_autoEnabled ? 1 : 0;
                if (now != g_autoLast)
                {
                    g_autoLast = now;
                    L("autoplay: global=" + (globalOn ? 1 : 0) + " folder=" + g_currentFolder + " per=" + (perSong ? 1 : 0) + " -> " + now);
                }
            }
            if (self != IntPtr.Zero && g_rgmOff >= 0) *(byte*)(self + g_rgmOff) = (byte)(g_autoEnabled ? 1 : 0);
            if (g_customActive && !g_customPreview) ApplyCustomVolume();
            lock (g_cs)
            {
                UnpatchTarget(g_rgmSite);
                ((delegate* unmanaged<IntPtr, IntPtr, void>)g_rgmSite.target)(self, methodInfo);
                PatchTarget(g_rgmSite);
            }
            return IntPtr.Zero;
        }

        if (id == HOOK_PLAYING)
        {
            if (g_customActive)
            {
                if (g_customChannel != IntPtr.Zero && p_channel_playing != null)
                {
                    int isPlaying = 0;
                    if (p_channel_playing(g_customChannel, &isPlaying) == 0) return (IntPtr)(isPlaying != 0 ? 1 : 0);
                }
                return (IntPtr)1;
            }
            IntPtr self = (IntPtr)regs[5];
            IntPtr methodInfo = (IntPtr)regs[4];
            lock (g_cs)
            {
                UnpatchTarget(g_playingSite);
                bool r = ((delegate* unmanaged<IntPtr, IntPtr, byte>)g_playingSite.target)(self, methodInfo) != 0;
                PatchTarget(g_playingSite);
                return (IntPtr)(r ? 1 : 0);
            }
        }

        if (id == HOOK_VIS)
        {
            IntPtr refStruct = (IntPtr)regs[4];
            if (g_customActive && g_fftDsp != IntPtr.Zero && refStruct != IntPtr.Zero && p_dsp_get_param != null && g_intptrClass != IntPtr.Zero)
            {
                IntPtr data = IntPtr.Zero;
                uint len = 0;
                int r = p_dsp_get_param(g_fftDsp, 4, &data, &len, null, 0);
                if (r == 0 && data != IntPtr.Zero)
                {
                    int nlen = *(int*)data;
                    int nch = *(int*)(data + 4);
                    IntPtr* spec = (IntPtr*)(data + 8);
                    if (nlen > 0 && nch > 0 && nch <= 32)
                    {
                        if (g_fftArr == IntPtr.Zero)
                        {
                            g_fftArr = p_array_new(g_intptrClass, (UIntPtr)32);
                            if (g_fftArr != IntPtr.Zero) p_gchandle_new(g_fftArr, 0);
                        }
                        if (g_fftArr != IntPtr.Zero)
                        {
                            IntPtr* dst = (IntPtr*)(g_fftArr + 0x20);
                            for (int i = 0; i < 32; i++) dst[i] = i < nch ? spec[i] : IntPtr.Zero;
                            *(int*)(refStruct + 16) = nlen;
                            *(int*)(refStruct + 20) = nch;
                            *(IntPtr*)(refStruct + 24) = g_fftArr;
                            return (IntPtr)1;
                        }
                    }
                }
            }
            IntPtr self = (IntPtr)regs[5];
            IntPtr methodInfo = (IntPtr)regs[3];
            lock (g_cs)
            {
                UnpatchTarget(g_visSite);
                bool r2 = ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, byte>)g_visSite.target)(self, refStruct, methodInfo) != 0;
                PatchTarget(g_visSite);
                return (IntPtr)(r2 ? 1 : 0);
            }
        }

        if (id == HOOK_PLAYDATA || id == HOOK_PLAYBGM)
        {
            PatchSite playSite = id == HOOK_PLAYDATA ? g_playDataBgmSite : g_playBgmSite;
            IntPtr audioMgr = (IntPtr)regs[5];
            IntPtr nameObj = (IntPtr)regs[4];
            string folder = "";
            if (nameObj != IntPtr.Zero)
            {
                string nm = Il2CppStringToUtf8(nameObj);
                folder = FolderFromAudioName(nm);
            }
            if (folder.Length > 0 && g_audio.ContainsKey(folder))
            {
                if (StartCustomAudio(audioMgr, true, folder)) return IntPtr.Zero;
            }
            StopCustomAudio();
            IntPtr methodInfo = (IntPtr)regs[2];
            lock (g_cs)
            {
                UnpatchTarget(playSite);
                ((delegate* unmanaged<IntPtr, IntPtr, byte, IntPtr, void>)playSite.target)(audioMgr, nameObj, (byte)(regs[3] & 0xFF), methodInfo);
                PatchTarget(playSite);
            }
            StopCustomAudio();
            return IntPtr.Zero;
        }

        if (id == HOOK_STARTTIME)
        {
            IntPtr self = (IntPtr)regs[5];
            double* outp = (double*)regs[4];
            if (g_customActive)
            {
                if (outp != null) *outp = g_customStartDsp;
                return (IntPtr)1;
            }
            IntPtr methodInfo = (IntPtr)regs[3];
            lock (g_cs)
            {
                UnpatchTarget(g_startSite);
                bool r = ((delegate* unmanaged<IntPtr, double*, IntPtr, byte>)g_startSite.target)(self, outp, methodInfo) != 0;
                PatchTarget(g_startSite);
                return (IntPtr)(r ? 1 : 0);
            }
        }

        if (id == HOOK_STOP)
        {
            if (g_customActive) { L("audio: stop (custom)"); StopCustomAudio(); return IntPtr.Zero; }
            IntPtr self = (IntPtr)regs[5];
            IntPtr methodInfo = (IntPtr)regs[4];
            lock (g_cs)
            {
                UnpatchTarget(g_stopSite);
                ((delegate* unmanaged<IntPtr, IntPtr, void>)g_stopSite.target)(self, methodInfo);
                PatchTarget(g_stopSite);
            }
            return IntPtr.Zero;
        }

        if (id == HOOK_PAUSE)
        {
            if (g_customActive)
            {
                if (g_customChannel != IntPtr.Zero && p_set_paused != null) p_set_paused(g_customChannel, (regs[4] & 0xFF) != 0 ? 1 : 0);
                return IntPtr.Zero;
            }
            IntPtr self = (IntPtr)regs[5];
            byte arg = (byte)(regs[4] & 0xFF);
            IntPtr methodInfo = (IntPtr)regs[3];
            lock (g_cs)
            {
                UnpatchTarget(g_pauseSite);
                ((delegate* unmanaged<IntPtr, byte, IntPtr, void>)g_pauseSite.target)(self, arg, methodInfo);
                PatchTarget(g_pauseSite);
            }
            return IntPtr.Zero;
        }

        if (id == HOOK_SEEK)
        {
            if (g_customActive)
            {
                int ms = (int)regs[4];
                if (ms < 0) ms = 0;
                if (g_customChannel != IntPtr.Zero && p_channel_setpos != null) p_channel_setpos(g_customChannel, (uint)ms, 1);
                double now = CallDspTime((IntPtr)regs[5]);
                if (now > 0) g_customStartDsp = now - ms / 1000.0;
                L("audio: seek custom to " + ms + "ms");
                return IntPtr.Zero;
            }
            IntPtr self = (IntPtr)regs[5];
            int arg = (int)regs[4];
            IntPtr methodInfo = (IntPtr)regs[3];
            lock (g_cs)
            {
                UnpatchTarget(g_seekSite);
                ((delegate* unmanaged<IntPtr, int, IntPtr, void>)g_seekSite.target)(self, arg, methodInfo);
                PatchTarget(g_seekSite);
            }
            return IntPtr.Zero;
        }

        if (id == HOOK_SETTINGS_INIT)
        {
            IntPtr self = (IntPtr)regs[5];
            IntPtr methodInfo = (IntPtr)regs[4];
            lock (g_cs)
            {
                UnpatchTarget(g_settingInitSite);
                ((delegate* unmanaged<IntPtr, IntPtr, void>)g_settingInitSite.target)(self, methodInfo);
                PatchTarget(g_settingInitSite);
            }
            InjectAutoplayToggle(self);
            return IntPtr.Zero;
        }

        if (id == HOOK_TOGGLE_SET)
        {
            IntPtr self = (IntPtr)regs[5];
            byte value = (byte)(regs[4] & 0xFF);
            byte send = (byte)(regs[3] & 0xFF);
            IntPtr methodInfo = (IntPtr)regs[2];
            lock (g_cs)
            {
                UnpatchTarget(g_toggleSetSite);
                ((delegate* unmanaged<IntPtr, byte, byte, IntPtr, void>)g_toggleSetSite.target)(self, value, send, methodInfo);
                PatchTarget(g_toggleSetSite);
            }
            if (g_uiInjected && self == g_uiToggle) ApplyToggleStateFromToggle();
            return IntPtr.Zero;
        }

        if (id == HOOK_SHOW_MUSIC)
        {
            IntPtr self = (IntPtr)regs[5];
            IntPtr methodInfo = (IntPtr)regs[4];
            lock (g_cs)
            {
                UnpatchTarget(g_showMusicSite);
                ((delegate* unmanaged<IntPtr, IntPtr, void>)g_showMusicSite.target)(self, methodInfo);
                PatchTarget(g_showMusicSite);
            }
            if (!g_uiInjected) InjectAutoplayToggle(self);
            RefreshInjectedUi();
            return IntPtr.Zero;
        }

        if (id == HOOK_SET_MUSIC_VOL)
        {
            float vol = g_captureSlot != IntPtr.Zero ? *(float*)g_captureSlot : 1f;
            IntPtr self = (IntPtr)regs[5];
            IntPtr methodInfo = (IntPtr)regs[4];
            lock (g_cs)
            {
                UnpatchTarget(g_setMusicVolSite);
                ((delegate* unmanaged<IntPtr, float, IntPtr, void>)g_setMusicVolSite.target)(self, vol, methodInfo);
                PatchTarget(g_setMusicVolSite);
            }
            if (g_customActive && g_customPreview)
            {
                g_customFade = Clamp01(vol);
                ApplyCustomVolume();
                if (vol <= 0.0001f || vol >= 0.999f) L("audio: preview volume " + g_customFade.ToString("F3") + " -> effective " + (g_customBaseVol * g_customFade).ToString("F3"));
            }
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }
}
