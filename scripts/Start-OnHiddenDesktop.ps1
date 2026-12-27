# 見えないデスクトップ（ユーザーの画面とは別の、Windows の「デスクトップ」）でプログラムを起動する。
# 窓を開くテストをユーザーの画面で回すと、窓が出るたびに前面を奪い、全画面のゲームが最小化される（2026-12-27）。
# 別のデスクトップの窓は、ユーザーの画面には出ず、前面も取れない。子のプロセス（シェーダーのコンパイラーなど）も同じデスクトップに入る。
# 使い方: . .\scripts\Start-OnHiddenDesktop.ps1; $h = Start-OnHiddenDesktop <exe> <引数の並び>; $h.Process.WaitForExit(); $h.Close()

if (-not ('Iroca.HiddenDesktop' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Iroca {
    /// <summary>見えないデスクトップと、そこで動かしたプログラム。</summary>
    public sealed class HiddenDesktop {
        private const uint GenericAll = 0x10000000;
        private const uint BelowNormalPriority = 0x00004000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo {
            public int Size;
            public string Reserved, Desktop, Title;
            public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
            public short ShowWindow, Reserved2Size;
            public IntPtr Reserved2, StdInput, StdOutput, StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processSecurity, IntPtr threadSecurity,
            bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInformation information);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private IntPtr _desktop;

        public Process Process { get; private set; }

        /// <summary>file を、新しい見えないデスクトップ name で、低い優先度で起動する。arguments は引用符まで付けたコマンドラインの続き。</summary>
        public static HiddenDesktop Start(string name, string file, string arguments) {
            IntPtr desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
            if (desktop == IntPtr.Zero) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "見えないデスクトップを作れません");
            }
            var startup = new StartupInfo { Desktop = "WinSta0\\" + name };
            startup.Size = Marshal.SizeOf(typeof(StartupInfo));
            ProcessInformation information;
            if (!CreateProcess(file, new StringBuilder("\"" + file + "\" " + arguments), IntPtr.Zero, IntPtr.Zero, false, BelowNormalPriority, IntPtr.Zero, null, ref startup, out information)) {
                int error = Marshal.GetLastWin32Error();
                CloseDesktop(desktop);
                throw new Win32Exception(error, "起動できません: " + file);
            }
            Process process = Process.GetProcessById(information.ProcessId);
            IntPtr opened = process.Handle;     // 終わった後に ExitCode を読めるように、先に開いておく
            CloseHandle(information.Thread);
            CloseHandle(information.Process);
            return new HiddenDesktop { _desktop = desktop, Process = process };
        }

        /// <summary>デスクトップを手放す（中のプログラムが全部終われば消える）。</summary>
        public void Close() {
            if (_desktop != IntPtr.Zero) {
                CloseDesktop(_desktop);
                _desktop = IntPtr.Zero;
            }
        }
    }
}
"@
}

function Start-OnHiddenDesktop([string]$FilePath, [string[]]$ArgumentList) {
    return [Iroca.HiddenDesktop]::Start("IrocaTests-$PID", $FilePath, ($ArgumentList -join ' '))
}
