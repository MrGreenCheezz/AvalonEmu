namespace AlbionLocal.Photon.Serialization;

/// <summary>Photon operation request: one code byte plus a parameter table.</summary>
public sealed class OperationRequest(byte code, Dictionary<byte, object?>? parameters = null)
{
    public byte Code { get; } = code;
    public Dictionary<byte, object?> Parameters { get; } = parameters ?? new();
    public override string ToString() => $"OperationRequest(code {Code}, {Parameters.Count} params)";
}

/// <summary>Photon operation response. ReturnCode/DebugMessage travel in the header, not the parameter table.</summary>
public sealed class OperationResponse(byte code, Dictionary<byte, object?>? parameters = null)
{
    public byte Code { get; } = code;
    public short ReturnCode { get; set; }
    public string? DebugMessage { get; set; }
    public Dictionary<byte, object?> Parameters { get; } = parameters ?? new();
    public override string ToString() => $"OperationResponse(code {Code}, rc {ReturnCode}, {Parameters.Count} params)";
}

/// <summary>Photon event: one code byte plus a parameter table.</summary>
public sealed class EventData(byte code, Dictionary<byte, object?>? parameters = null)
{
    public byte Code { get; } = code;
    public Dictionary<byte, object?> Parameters { get; } = parameters ?? new();

    /// <summary>
    /// Built once for many clients (a broadcast): <see cref="PhotonPeer"/> serializes its plain message once and sends the same bytes to each
    /// (<see cref="PhotonPeer.PlainEventMessage"/>); an encrypted send still encrypts per client. Never changed after its first send.
    /// </summary>
    public bool Shared { get; init; }

    /// <summary>The plain message of a <see cref="Shared"/> event, once serialized.</summary>
    internal byte[]? PlainMessage { get; set; }
    public override string ToString() => $"EventData(code {Code}, {Parameters.Count} params)";
}
