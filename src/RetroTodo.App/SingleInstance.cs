using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RetroTodo.App;

/// <summary>One running copy per data folder. Later copies hand over what they were asked to do and close.</summary>
public sealed partial class SingleInstance : IDisposable
{
    private const uint AnyProcess = uint.MaxValue;
    private readonly string _name;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _closing = new();

    public SingleInstance(string folder)
    {
        _name = "RetroTodo-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16];
        _mutex = new Mutex(false, @"Local\" + _name, out var first);
        IsFirst = first;
    }

    public bool IsFirst { get; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint process);

    public void HandOver(string command)
    {
        AllowSetForegroundWindow(AnyProcess); // so the running copy may bring its note forward
        try
        {
            using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            using var writer = new StreamWriter(pipe);
            writer.WriteLine(command);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // The other copy is just closing. There is nobody to tell.
        }
    }

    /// <param name="received">Called on the current thread's context.</param>
    public async void Listen(Action<string> received)
    {
        while (!_closing.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_closing.Token);
                using var reader = new StreamReader(pipe);
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                patience.CancelAfter(TimeSpan.FromSeconds(5));
                if (await reader.ReadLineAsync(patience.Token) is { } command) received(command);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                // Closing, or a copy that gave up halfway.
            }
        }
    }

    public void Dispose()
    {
        _closing.Cancel();
        _mutex.Dispose();
    }
}
