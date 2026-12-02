// version.dll proxy. Every export forwards to the renamed real DLL
// (version_orig.dll) through its import library, so the loader binds these
// pointers before any game code runs.
#include <windows.h>

extern "C" {
extern BOOL (WINAPI *__imp_GetFileVersionInfoA)(LPCSTR, DWORD, DWORD, LPVOID);
extern BOOL (WINAPI *__imp_GetFileVersionInfoW)(LPCWSTR, DWORD, DWORD, LPVOID);
extern BOOL (WINAPI *__imp_GetFileVersionInfoByHandle)(DWORD, HANDLE, LPVOID, LPVOID);
extern BOOL (WINAPI *__imp_GetFileVersionInfoExA)(DWORD, LPCSTR, DWORD, DWORD, LPVOID);
extern BOOL (WINAPI *__imp_GetFileVersionInfoExW)(DWORD, LPCWSTR, DWORD, DWORD, LPVOID);
extern DWORD (WINAPI *__imp_GetFileVersionInfoSizeA)(LPCSTR, LPDWORD);
extern DWORD (WINAPI *__imp_GetFileVersionInfoSizeW)(LPCWSTR, LPDWORD);
extern DWORD (WINAPI *__imp_GetFileVersionInfoSizeExA)(DWORD, LPCSTR, LPDWORD);
extern DWORD (WINAPI *__imp_GetFileVersionInfoSizeExW)(DWORD, LPCWSTR, LPDWORD);
extern DWORD (WINAPI *__imp_VerFindFileA)(DWORD, LPCSTR, LPCSTR, LPCSTR, LPSTR, PUINT, LPSTR, PUINT);
extern DWORD (WINAPI *__imp_VerFindFileW)(DWORD, LPCWSTR, LPCWSTR, LPCWSTR, LPWSTR, PUINT, LPWSTR, PUINT);
extern DWORD (WINAPI *__imp_VerInstallFileA)(DWORD, LPCSTR, LPCSTR, LPCSTR, LPCSTR, LPSTR, PUINT);
extern DWORD (WINAPI *__imp_VerInstallFileW)(DWORD, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, LPWSTR, PUINT);
extern DWORD (WINAPI *__imp_VerLanguageNameA)(DWORD, LPSTR, DWORD);
extern DWORD (WINAPI *__imp_VerLanguageNameW)(DWORD, LPWSTR, DWORD);
extern BOOL (WINAPI *__imp_VerQueryValueA)(LPCVOID, LPCSTR, LPVOID*, PUINT);
extern BOOL (WINAPI *__imp_VerQueryValueW)(LPCVOID, LPCWSTR, LPVOID*, PUINT);
}

extern "C" __declspec(dllexport) void* LWMC_Imp() { return (void*)__imp_GetFileVersionInfoSizeW; }

extern "C" {
__declspec(dllexport) BOOL WINAPI LWMC_GetFileVersionInfoA(LPCSTR a, DWORD b, DWORD c, LPVOID d) { return __imp_GetFileVersionInfoA(a, b, c, d); }
__declspec(dllexport) BOOL WINAPI LWMC_GetFileVersionInfoW(LPCWSTR a, DWORD b, DWORD c, LPVOID d) { return __imp_GetFileVersionInfoW(a, b, c, d); }
__declspec(dllexport) BOOL WINAPI LWMC_GetFileVersionInfoByHandle(DWORD a, HANDLE b, LPVOID c, LPVOID d) { return __imp_GetFileVersionInfoByHandle(a, b, c, d); }
__declspec(dllexport) BOOL WINAPI LWMC_GetFileVersionInfoExA(DWORD a, LPCSTR b, DWORD c, DWORD d, LPVOID e) { return __imp_GetFileVersionInfoExA(a, b, c, d, e); }
__declspec(dllexport) BOOL WINAPI LWMC_GetFileVersionInfoExW(DWORD a, LPCWSTR b, DWORD c, DWORD d, LPVOID e) { return __imp_GetFileVersionInfoExW(a, b, c, d, e); }
__declspec(dllexport) DWORD WINAPI LWMC_GetFileVersionInfoSizeA(LPCSTR a, LPDWORD b) { return __imp_GetFileVersionInfoSizeA(a, b); }
__declspec(dllexport) DWORD WINAPI LWMC_GetFileVersionInfoSizeW(LPCWSTR a, LPDWORD b) { return __imp_GetFileVersionInfoSizeW(a, b); }
__declspec(dllexport) DWORD WINAPI LWMC_GetFileVersionInfoSizeExA(DWORD a, LPCSTR b, LPDWORD c) { return __imp_GetFileVersionInfoSizeExA(a, b, c); }
__declspec(dllexport) DWORD WINAPI LWMC_GetFileVersionInfoSizeExW(DWORD a, LPCWSTR b, LPDWORD c) { return __imp_GetFileVersionInfoSizeExW(a, b, c); }
__declspec(dllexport) DWORD WINAPI LWMC_VerFindFileA(DWORD a, LPCSTR b, LPCSTR c, LPCSTR d, LPSTR e, PUINT f, LPSTR g, PUINT h) { return __imp_VerFindFileA(a, b, c, d, e, f, g, h); }
__declspec(dllexport) DWORD WINAPI LWMC_VerFindFileW(DWORD a, LPCWSTR b, LPCWSTR c, LPCWSTR d, LPWSTR e, PUINT f, LPWSTR g, PUINT h) { return __imp_VerFindFileW(a, b, c, d, e, f, g, h); }
__declspec(dllexport) DWORD WINAPI LWMC_VerInstallFileA(DWORD a, LPCSTR b, LPCSTR c, LPCSTR d, LPCSTR e, LPSTR f, PUINT g) { return __imp_VerInstallFileA(a, b, c, d, e, f, g); }
__declspec(dllexport) DWORD WINAPI LWMC_VerInstallFileW(DWORD a, LPCWSTR b, LPCWSTR c, LPCWSTR d, LPCWSTR e, LPWSTR f, PUINT g) { return __imp_VerInstallFileW(a, b, c, d, e, f, g); }
__declspec(dllexport) DWORD WINAPI LWMC_VerLanguageNameA(DWORD a, LPSTR b, DWORD c) { return __imp_VerLanguageNameA(a, b, c); }
__declspec(dllexport) DWORD WINAPI LWMC_VerLanguageNameW(DWORD a, LPWSTR b, DWORD c) { return __imp_VerLanguageNameW(a, b, c); }
__declspec(dllexport) BOOL WINAPI LWMC_VerQueryValueA(LPCVOID a, LPCSTR b, LPVOID* c, PUINT d) { return __imp_VerQueryValueA(a, b, c, d); }
__declspec(dllexport) BOOL WINAPI LWMC_VerQueryValueW(LPCVOID a, LPCWSTR b, LPVOID* c, PUINT d) { return __imp_VerQueryValueW(a, b, c, d); }
}
