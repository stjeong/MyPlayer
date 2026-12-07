using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace MyPlayer;

/// <summary>
/// 실행 파일 인스턴스를 하나만 유지한다.
/// 첫 인스턴스는 이름 있는 뮤텍스를 잡고 파이프 서버를 연다. 다음 인스턴스는 열 파일 경로(없으면 빈 줄)를
/// 파이프로 넘기고 종료하며, 첫 인스턴스는 창을 앞으로 가져오고 그 파일을 연다.
/// 이름은 사용자 세션마다 따로(Local\, 사용자 이름 포함)라 다른 사용자의 인스턴스와 섞이지 않는다.
/// </summary>
internal static class SingleInstance
{
    private static readonly string Name = "MyPlayer.SingleInstance." + Environment.UserName;
    private static Mutex? _mutex;

    /// <summary>첫 인스턴스면 true(뮤텍스를 계속 잡고 있음).</summary>
    public static bool TryBecomePrimary()
    {
        _mutex = new Mutex(true, @"Local\" + Name, out bool created);
        if (!created)
        {
            _mutex.Dispose();
            _mutex = null;
        }
        return created;
    }

    /// <summary>
    /// 기존 인스턴스에 파일 경로(또는 null)를 넘긴다. 성공하면 true.
    /// 기존 인스턴스가 창을 앞으로 가져올 수 있도록 전경 전환을 허락해 둔다.
    /// </summary>
    public static bool SendToPrimary(string? file)
    {
        try
        {
            AllowSetForegroundWindow(ASFW_ANY);
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            pipe.Connect(3000);
            byte[] data = Encoding.UTF8.GetBytes((file ?? "") + "\n");
            pipe.Write(data, 0, data.Length);
            pipe.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>다른 인스턴스의 요청을 받는 서버를 백그라운드에서 돌린다. received는 작업 스레드에서 호출된다.</summary>
    public static void StartServer(Action<string?> received)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    string? line = reader.ReadLine();
                    received(string.IsNullOrWhiteSpace(line) ? null : line.Trim());
                }
                catch
                {
                    Thread.Sleep(200); // 연결 오류는 무시하고 다시 기다린다.
                }
            }
        })
        { IsBackground = true, Name = "SingleInstanceServer" };
        thread.Start();
    }

    private const int ASFW_ANY = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
