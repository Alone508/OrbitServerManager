using System.Buffers.Binary;
using System.Text.Json;

namespace Orbit.Contracts;

public record Request(string Operation, string InstanceId = "", Guid RequestId = default, int Version = Protocol.Version,
    ImportForm? Import = null, string? Text = null, long Cursor = 0,
    CreateForm? Create = null, EditForm? Edit = null, bool Confirmed = false, bool AcceptEula = false);
public record CreateForm(string Root, string Engine, string Version = "1.21.1", string Build = "", string Jar = "",
    int Port = 25565, int Memory = 1024, string Java = "", int DownloadJava = 0,
    string Python = "", string Mcdr = "", string Handler = "vanilla_handler", string Jvm = "");
public record EditForm(string Action, string Path, string Content = "", string? Original = null);
public record ImportForm(string Root, string Jar = "", string Java = "", string Python = "",
    string Config = "config.yml", string Permission = "permission.yml", string Encoding = "utf-8");
public record LogEntry(long Sequence, string Source, string Text);
public record InstanceView(string Id, string Name, string Mode, string Wrapper, string Game, long Generation, string? Directory = null, int? Pid = null);
public record Response(long Revision, InstanceView[] Instances, string? Error = null, int Version = Protocol.Version,
    string? Preview = null, string? Ticket = null, LogEntry[]? Logs = null, Guid? AgentId = null);

public static class Protocol
{
    public const int Version = 2;
    public static string PipeName => $"orbit-v2-{Environment.UserName}";
    private const int MaxBytes = 2 * 1024 * 1024;

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > MaxBytes) throw new InvalidDataException();
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, bytes.Length);
        await stream.WriteAsync(size, token);
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
    }

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] size = new byte[4];
        await stream.ReadExactlyAsync(size, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (length is <= 0 or > MaxBytes) throw new InvalidDataException();
        byte[] bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, token);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException();
    }
}
