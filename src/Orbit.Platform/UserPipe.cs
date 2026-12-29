using System.IO.Pipes;

namespace Orbit.Platform;

public static class UserPipe
{
    public static NamedPipeServerStream Create(string name) =>
        new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
}
