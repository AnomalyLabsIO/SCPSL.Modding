"""Run a fixture player under a private Windows job and capture its dialogs."""

import ctypes as c
from ctypes import wintypes as w
import os
import socket
import subprocess
import tempfile
import time

kernel = c.WinDLL("kernel32", use_last_error=True)
user = c.WinDLL("user32", use_last_error=True)
callback = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)

def api(lib, name, result, *params):
    fn = getattr(lib, name)
    fn.argtypes, fn.restype = params, result
    return fn

create_job = api(kernel, "CreateJobObjectW", w.HANDLE, c.c_void_p, w.LPCWSTR)
assign_job = api(kernel, "AssignProcessToJobObject", w.BOOL, w.HANDLE, w.HANDLE)
job_query = api(kernel, "QueryInformationJobObject", w.BOOL, w.HANDLE, c.c_int,
                c.c_void_p, w.DWORD, c.POINTER(w.DWORD))
terminate_job = api(kernel, "TerminateJobObject", w.BOOL, w.HANDLE, w.UINT)
close = api(kernel, "CloseHandle", w.BOOL, w.HANDLE)
get_pid = api(user, "GetWindowThreadProcessId", w.DWORD, w.HWND, c.POINTER(w.DWORD))
get_class = api(user, "GetClassNameW", c.c_int, w.HWND, w.LPWSTR, c.c_int)
send = api(user, "SendMessageTimeoutW", w.LPARAM, w.HWND, w.UINT, w.WPARAM,
           w.LPARAM, w.UINT, w.UINT, c.POINTER(c.c_size_t))
post = api(user, "PostMessageW", w.BOOL, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
enum_windows = api(user, "EnumWindows", w.BOOL, callback, w.LPARAM)
enum_children = api(user, "EnumChildWindows", w.BOOL, w.HWND, callback, w.LPARAM)

class ProcessList(c.Structure):
    _fields_ = [("assigned", w.DWORD), ("count", w.DWORD), ("pids", c.c_size_t * 128)]

def job_processes(job):
    data = ProcessList()
    if not job_query(job, 3, c.byref(data), c.sizeof(data), None):
        raise c.WinError(c.get_last_error())
    return set(data.pids[:data.count])

def window_text(handle):
    buf = c.create_unicode_buffer(8192)
    copied = c.c_size_t()
    if send(handle, 0x000D, len(buf), c.addressof(buf), 0x2, 150, c.byref(copied)):
        return buf.value
    return ""

def poll_dialogs(job, captured, dismissed):
    pids = job_processes(job)
    @callback
    def window(handle, unused):
        pid = w.DWORD()
        get_pid(handle, c.byref(pid))
        if pid.value not in pids:
            return True
        cls = c.create_unicode_buffer(64)
        if not get_class(handle, cls, len(cls)) or cls.value != "#32770":
            return True
        lines = []
        @callback
        def child(control, unused):
            text = window_text(control)
            if text:
                lines.append(text)
            return True
        enum_children(handle, child, 0)
        # MessageBox creates its OK button before populating the message static.
        # Leave it open until the next poll if we have not captured the diagnostic yet.
        if not lines or lines == ["OK"]:
            return True
        record = (pid.value, handle, window_text(handle), tuple(lines))
        if record not in dismissed:
            dismissed.add(record)
            captured.append({"pid": pid.value, "title": record[2], "text": lines})
        post(handle, 0x0010, 0, 0) # WM_CLOSE dismisses the target's own dialog.
        return True
    enum_windows(window, 0)

def run(executable, timeout, args, environment=None):
    base = executable.parent
    dialogs, seen = [], set()
    job = create_job(None, None)
    if not job:
        raise c.WinError(c.get_last_error())
    try:
        with socket.socket() as refused, tempfile.TemporaryFile(dir=base) as out, tempfile.TemporaryFile(dir=base) as err:
            refused.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            refused.bind(("127.0.0.1", 0))  # Reserve a TCP port with no listening socket.
            proxy = f"http://127.0.0.1:{refused.getsockname()[1]}"
            env = os.environ.copy()
            env.update(environment or {})
            env.update(HTTP_PROXY=proxy, HTTPS_PROXY=proxy, ALL_PROXY=proxy, NO_PROXY="")
            info = subprocess.STARTUPINFO(dwFlags=subprocess.STARTF_USESHOWWINDOW,
                                          wShowWindow=subprocess.SW_HIDE)
            child = subprocess.Popen([str(executable), *args], cwd=executable.parent,
                                     stdout=out, stderr=err, stdin=subprocess.DEVNULL,
                                     env=env, startupinfo=info)
            if not assign_job(job, int(child._handle)):
                failure = c.WinError(c.get_last_error())
                child.kill()
                child.wait(timeout=5)
                raise failure
            deadline = time.monotonic() + timeout
            timed_out = False
            try:
                while child.poll() is None:
                    poll_dialogs(job, dialogs, seen)
                    if time.monotonic() >= deadline:
                        timed_out = True
                        break
                    time.sleep(0.08)
            finally:
                # Windows terminates only this newly created job's processes.
                terminate_job(job, 124)
                child.wait(timeout=5)
            out.seek(0)
            err.seek(0)
            return {"exitCode": child.returncode, "timedOut": timed_out, "dialogs": dialogs,
                    "stdout": out.read().decode("utf-8", "replace"), "stderr": err.read().decode("utf-8", "replace")}
    finally:
        close(job)
