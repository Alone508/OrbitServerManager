using System.Buffers.Binary;
using System.Text.Json;

namespace Orbit.Contracts;

public record Request(string Operation, string InstanceId = "", Guid RequestId = default, int Version = 1);
public record InstanceView(string Id, string Name, string Mode, string Wrapper, string Game, long Generation);
public record Response(long Revision, InstanceView[] Instances, string? Error = null, int Version = 1);

public static class Protocol
{
    public const int Version = 1;
    public static string PipeName => $"orbit-v1-{Environment.UserName}";
    private const int MaxBytes = 65536;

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
