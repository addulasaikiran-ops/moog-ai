using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Moog.CloudTerminal.Agent;

/// <summary>
/// Owns one ConPTY-backed shell process. The caller must run this process under a
/// dedicated, non-administrator Windows identity and provide a private workspace.
/// </summary>
public sealed class ConPtySession : IAsyncDisposable
{
    private readonly string _workspace;
    private SafeFileHandle? _input;
    private SafeFileHandle? _output;
    private IntPtr _pseudoConsole;
    private IntPtr _process;
    private IntPtr _thread;
    private FileStream? _outputStream;
    private bool _disposed;

    public ConPtySession(string workspace)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("MOOG ConPTY sessions require Windows.");
        _workspace = Path.GetFullPath(workspace);
    }

    public uint ProcessId { get; private set; }

    public async Task StartAsync(string shell, int columns = 120, int rows = 30, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pseudoConsole != IntPtr.Zero)
            throw new InvalidOperationException("This terminal session has already started.");
        if (columns is < 20 or > 300 || rows is < 5 or > 200)
            throw new ArgumentOutOfRangeException(nameof(columns), "Terminal dimensions are outside the supported range.");

        Directory.CreateDirectory(_workspace);
        var (application, arguments) = ResolveShell(shell);
        var commandLine = new StringBuilder($"\"{application}\" {arguments}");
        SafeFileHandle? ptyInput = null;
        SafeFileHandle? ptyOutput = null;
        SafeFileHandle? appInput = null;
        SafeFileHandle? appOutput = null;
        IntPtr attributeList = IntPtr.Zero;
        var attributeListInitialized = false;

        try
        {
            if (!NativeMethods.CreatePipe(out ptyInput, out appInput, IntPtr.Zero, 0))
                ThrowLastWin32("CreatePipe(input)");
            if (!NativeMethods.CreatePipe(out appOutput, out ptyOutput, IntPtr.Zero, 0))
                ThrowLastWin32("CreatePipe(output)");

            var hr = NativeMethods.CreatePseudoConsole(new NativeMethods.Coord((short)columns, (short)rows), ptyInput, ptyOutput, 0, out _pseudoConsole);
            if (hr != 0)
                Marshal.ThrowExceptionForHR(hr);

            IntPtr attributeListSize = IntPtr.Zero;
            _ = NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeListSize);
            if (attributeListSize == IntPtr.Zero)
                ThrowLastWin32("InitializeProcThreadAttributeList(size)");
            attributeList = Marshal.AllocHGlobal(attributeListSize);
            if (!NativeMethods.InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize))
                ThrowLastWin32("InitializeProcThreadAttributeList");
            attributeListInitialized = true;

            var startup = new NativeMethods.StartupInfoEx
            {
                StartupInfo = new NativeMethods.StartupInfo { cb = Marshal.SizeOf<NativeMethods.StartupInfoEx>() },
                lpAttributeList = attributeList
            };
            if (!NativeMethods.UpdateProcThreadAttribute(
                attributeList, 0, (IntPtr)NativeMethods.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                _pseudoConsole, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                ThrowLastWin32("UpdateProcThreadAttribute");

            var mutableCommandLine = new StringBuilder(commandLine.ToString());
            if (!NativeMethods.CreateProcessW(
                null, mutableCommandLine, IntPtr.Zero, IntPtr.Zero, false,
                NativeMethods.EXTENDED_STARTUPINFO_PRESENT | NativeMethods.CREATE_UNICODE_ENVIRONMENT,
                IntPtr.Zero, _workspace, ref startup, out var processInfo))
                ThrowLastWin32("CreateProcessW");

            _process = processInfo.hProcess;
            _thread = processInfo.hThread;
            ProcessId = processInfo.dwProcessId;

            // Microsoft documents that the PTY-side pipe handles are closed only
            // after CreateProcess has attached the child to the pseudoconsole.
            ptyInput.Dispose();
            ptyInput = null;
            ptyOutput.Dispose();
            ptyOutput = null;

            _input = appInput;
            _output = appOutput;
            appInput = null;
            appOutput = null;
            _outputStream = new FileStream(_output, FileAccess.Read, 4096, isAsync: false);
            await Task.CompletedTask.WaitAsync(cancellationToken);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
        finally
        {
            if (attributeList != IntPtr.Zero)
            {
                if (attributeListInitialized)
                    NativeMethods.DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
            }
            ptyInput?.Dispose();
            ptyOutput?.Dispose();
            appInput?.Dispose();
            appOutput?.Dispose();
        }
    }

    public Task WriteInputAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var input = _input ?? throw new InvalidOperationException("The terminal session is not running.");
        if (bytes.IsEmpty) return Task.CompletedTask;

        // Use the documented synchronous Win32 pipe API directly. This also lets
        // us detect a short write instead of silently assuming all input was sent.
        var payload = bytes.ToArray();
        if (!NativeMethods.WriteFile(input, payload, checked((uint)payload.Length), out var written, IntPtr.Zero))
            ThrowLastWin32("WriteFile(ConPTY input)");
        if (written != payload.Length)
            throw new IOException($"ConPTY accepted only {written} of {payload.Length} input bytes.");

        return Task.CompletedTask;
    }

    public async Task<int> ReadOutputAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var stream = _outputStream ?? throw new InvalidOperationException("The terminal session is not running.");
        var pipe = _output ?? throw new InvalidOperationException("The terminal session is not running.");

        // ConPTY requires synchronous pipe handles. Peek first so a worker never
        // blocks indefinitely in ReadFile while the WebSocket is being cancelled.
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!NativeMethods.PeekNamedPipe(pipe, IntPtr.Zero, 0, IntPtr.Zero, out var available, IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                if (error is 109 or 232) return 0; // ERROR_BROKEN_PIPE / ERROR_NO_DATA
                throw new System.ComponentModel.Win32Exception(error, "PeekNamedPipe(output)");
            }

            if (available > 0)
            {
                var count = (int)Math.Min((uint)buffer.Length, available);
                return stream.Read(buffer.Span[..count]);
            }

            await Task.Delay(15, cancellationToken);
        }
    }

    public void Resize(int columns, int rows)
    {
        if (_pseudoConsole == IntPtr.Zero) throw new InvalidOperationException("The terminal session is not running.");
        if (columns is < 20 or > 300 || rows is < 5 or > 200)
            throw new ArgumentOutOfRangeException(nameof(columns), "Terminal dimensions are outside the supported range.");
        var hr = NativeMethods.ResizePseudoConsole(_pseudoConsole, new NativeMethods.Coord((short)columns, (short)rows));
        if (hr != 0) Marshal.ThrowExceptionForHR(hr);
    }

    private static (string Application, string Arguments) ResolveShell(string shell)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return shell.ToLowerInvariant() switch
        {
            "cmd" => (Path.Combine(windows, "System32", "cmd.exe"), "/D /Q /K"),
            "powershell" => (Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"), "-NoLogo -NoProfile -NoExit"),
            _ => throw new ArgumentException("Only cmd and powershell shells are allowed.", nameof(shell))
        };
    }

    private static void ThrowLastWin32(string operation)
    {
        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), operation);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;

        _outputStream?.Dispose();
        _input?.Dispose();
        _output?.Dispose();

        if (_process != IntPtr.Zero)
        {
            _ = NativeMethods.TerminateProcess(_process, 0);
            _ = NativeMethods.WaitForSingleObject(_process, 5000);
        }
        if (_pseudoConsole != IntPtr.Zero)
        {
            NativeMethods.ClosePseudoConsole(_pseudoConsole);
            _pseudoConsole = IntPtr.Zero;
        }
        if (_thread != IntPtr.Zero) { _ = NativeMethods.CloseHandle(_thread); _thread = IntPtr.Zero; }
        if (_process != IntPtr.Zero) { _ = NativeMethods.CloseHandle(_process); _process = IntPtr.Zero; }
        return ValueTask.CompletedTask;
    }
}
