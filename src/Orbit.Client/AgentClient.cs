using System.IO.Pipes;
using System.Runtime.CompilerServices;
using Orbit.Contracts;

namespace Orbit.Client;

public sealed class AgentClient(string pipeName)
{
    private async Task<NamedPipeClientStream> ConnectAsync(Request request, CancellationToken token)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(1000, token);
            await Protocol.WriteAsync(pipe, request, token);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    public async Task<Response> SendAsync(Request request, CancellationToken token)
    {
        await using var pipe = await ConnectAsync(request, token);
        return await ReadAsync(pipe, token);
    }

    public async IAsyncEnumerable<Response> WatchAsync([EnumeratorCancellation] CancellationToken token)
    {
        await using var pipe = await ConnectAsync(new Request("Subscribe"), token);
        long revision = -1;
        while (true)
        {
            var response = await ReadAsync(pipe, token);
            if (response.Error != null) throw new InvalidDataException(response.Error);
            if (response.Revision <= revision) continue;
            revision = response.Revision;
            yield return response;
        }
    }

    private static async Task<Response> ReadAsync(Stream pipe, CancellationToken token)
    {
        var response = await Protocol.ReadAsync<Response>(pipe, token);
        if (response.Version != Protocol.Version) throw new InvalidDataException("Protocol mismatch");
        return response;
    }
}
