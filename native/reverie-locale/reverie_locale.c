// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

// Sets the locale of the Windows C library msvcrt.dll to "C" when the engine loads this extension, and does nothing else.
//
// Why: the engine (a MinGW build) compiles shaders on many threads, and its compiler reads decimal numbers through
// libstdc++, which saves, sets and restores the msvcrt.dll locale around each one. msvcrt.dll's setlocale can free a
// shared string twice when threads overlap while the locale is not "C", and Windows then ends the process
// (0xC0000374). In the "C" locale there is nothing to free twice. The engine loads extensions before it creates the
// display and the renderer, so this runs before the first shader is compiled.
//
// Built without a C runtime of its own (see build.ps1): the only imports are from kernel32.dll.

#include "gdextension_interface.h"

// The two Windows functions used and the one constant, declared here so that no system header is needed.
__declspec(dllimport) void *__stdcall LoadLibraryW(const wchar_t *name);
__declspec(dllimport) void *__stdcall GetProcAddress(void *library, const char *name);
#define MSVCRT_LC_ALL 0 // LC_ALL in msvcrt.dll

typedef char *(__cdecl *SetLocaleFunction)(int category, const char *locale);

static GDExtensionInterfaceGetProcAddress get_proc_address;

static int set_c_locale(void) {
	void *msvcrt = LoadLibraryW(L"msvcrt.dll");
	if (msvcrt == NULL) {
		return 0;
	}
	SetLocaleFunction set_locale = (SetLocaleFunction)GetProcAddress(msvcrt, "setlocale");
	return set_locale != NULL && set_locale(MSVCRT_LC_ALL, "C") != NULL;
}

// Registered only when the call failed: the one log line. It is written on the first frame, not when the main loop
// starts: the viewer attaches its log to the engine while its first scene is made ready, which is after the start call.
static void report_failure(void) {
	static int reported = 0;
	if (reported) {
		return;
	}
	reported = 1;
	GDExtensionInterfacePrintWarning print_warning = (GDExtensionInterfacePrintWarning)get_proc_address("print_warning");
	if (print_warning != NULL) {
		print_warning("Reverie could not set the msvcrt locale to C; a first start may end unexpectedly.",
				"reverie_locale_init", "reverie_locale.c", __LINE__, 0);
	}
}

static void nothing(void *userdata, GDExtensionInitializationLevel level) {
	(void)userdata;
	(void)level;
}

__declspec(dllexport) GDExtensionBool reverie_locale_init(GDExtensionInterfaceGetProcAddress p_get_proc_address,
		GDExtensionClassLibraryPtr p_library, GDExtensionInitialization *r_initialization) {
	r_initialization->minimum_initialization_level = GDEXTENSION_INITIALIZATION_CORE;
	r_initialization->userdata = NULL;
	r_initialization->initialize = nothing;
	r_initialization->deinitialize = nothing;

#ifdef REVERIE_LOCALE_TEST_FAILURE // a test build of the failure path (build.ps1 -TestFailure); never committed
	int done = 0;
#else
	int done = set_c_locale();
#endif
	if (!done) {
		get_proc_address = p_get_proc_address;
		GDExtensionInterfaceRegisterMainLoopCallbacks register_callbacks =
				(GDExtensionInterfaceRegisterMainLoopCallbacks)p_get_proc_address("register_main_loop_callbacks");
		if (register_callbacks != NULL) {
			static GDExtensionMainLoopCallbacks callbacks;
			callbacks.frame_func = report_failure;
			register_callbacks(p_library, &callbacks);
		}
	}
	return 1; // the viewer starts either way
}
