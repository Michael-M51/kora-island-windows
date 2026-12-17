using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

namespace KoraIsland.Drop;

public sealed class DropContext
{
    public required DropPairing Pairing { get; init; }
    public required DropOffers Offers { get; init; }
    public required LocalSendReceive Receive { get; init; }
    public required Func<string> ReceiveFolder { get; init; }
    public required LocalSendInfo Self { get; init; }
    public required Func<DropItem, ValueTask> ReceivedAsync { get; init; }
    public required Func<LocalSendInfo, IReadOnlyList<LocalSendFile>, IPAddress, CancellationToken, Task<bool>> AcceptAsync { get; init; }
    public Action? PersistPairing { get; init; }
    public Action<LocalSendInfo, IPAddress>? Discovered { get; init; }
    public string PcName => Self.Alias;
}
