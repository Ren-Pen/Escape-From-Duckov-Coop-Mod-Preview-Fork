using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Steamworks;

namespace EscapeFromDuckovCoopMod;

internal sealed partial class NativeSteamSocketsApi
{
    // SteamNetworkingSockets v012: combat first. Split the rest between
    // motion, events and state so continuous AI movement cannot starve
    // reliable health / inventory updates on a congested host.
    private const int LaneCount = SteamLanes.Count;
    private static readonly int[] Priorities = { 0, 1, 1, 1 };
    private static readonly ushort[] Weights = { 1, 4, 1, 3 };

    // Keep these separate from the receive buffer: dispatch can send replies.
    private readonly IntPtr[] _outgoing = new IntPtr[1];
    private readonly long[] _sendResult = new long[1];
    private Action<int, IntPtr[], long[]> _sendMessages;

    public bool TryConfigureLanes(uint connection)
    {
        try
        {
            return ConfigureLanes(new HSteamNetConnection(connection));
        }
        catch (Exception ex) when (BindingUnavailable(ex))
        {
            return false;
        }
    }

    private static bool BindingUnavailable(Exception ex) =>
        ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            or TypeLoadException or MissingMemberException or MarshalDirectiveException
            or NotSupportedException or ArgumentException or InvalidOperationException;

    // Keep optional bindings out of the caller's JIT compilation. Do all
    // capability checks before making the one change to the connection.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ConfigureLanes(HSteamNetConnection handle)
    {
        if (!CompatibleLayout()) return false;
        var sockets = GetSocketsV012();
        if (sockets == IntPtr.Zero ||
            ReadStatus(sockets, handle, out _, 1, out _) != EResult.k_EResultOK) return false;

        if (_sendMessages == null)
        {
            // Resolve the underlying native entry point before advertising
            // lanes. A delegate alone only resolves the managed wrapper.
            SteamNetworkingSockets.SendMessages(0, Array.Empty<IntPtr>(), Array.Empty<long>());
            _sendMessages = SteamNetworkingSockets.SendMessages;
        }
        var probe = SteamNetworkingUtils.AllocateMessage(1);
        if (probe == IntPtr.Zero) return false;
        try
        {
            if (Marshal.ReadIntPtr(probe) == IntPtr.Zero || Marshal.ReadInt32(probe, SizeOffset) != 1) return false;
        }
        finally { SteamNetworkingMessage_t.Release(probe); }

        return SteamNetworkingSockets.ConfigureConnectionLanes(handle, LaneCount, Priorities, Weights)
            == EResult.k_EResultOK;
    }

    public EResult SendOnLane(uint connection, byte[] data, int length, int flags, ushort lane)
    {
        if (_sendMessages == null || lane >= LaneCount || data == null || length <= 0 ||
            length > data.Length || length > SteamPacketCodec.MaxMessageSize)
            return EResult.k_EResultInvalidParam;

        IntPtr message = IntPtr.Zero;
        try
        {
            message = SteamNetworkingUtils.AllocateMessage(length);
            if (message == IntPtr.Zero) return EResult.k_EResultFail;
            var payload = Marshal.ReadIntPtr(message);
            if (payload == IntPtr.Zero || Marshal.ReadInt32(message, SizeOffset) != length)
                return EResult.k_EResultFail;

            // Steam owns the payload after SendMessages. The caller can recycle
            // its ArrayPool buffer immediately. Preserve Steam's release callbacks.
            Marshal.Copy(data, 0, payload, length);
            Marshal.WriteInt32(message, ConnectionOffset, unchecked((int)connection));
            Marshal.WriteInt32(message, FlagsOffset, flags);
            Marshal.WriteInt16(message, LaneOffset, (short)lane);

            lock (_outgoing)
            {
                _outgoing[0] = message;
                _sendResult[0] = 0;
                _sendMessages(1, _outgoing, _sendResult);
                // v012 consumes even failed sends. Never free or dereference it again.
                message = IntPtr.Zero;
                _outgoing[0] = IntPtr.Zero;
                var result = _sendResult[0];
                if (result > 0) return EResult.k_EResultOK;
                return result < 0 && result >= -int.MaxValue ? (EResult)(-result) : EResult.k_EResultFail;
            }
        }
        catch (Exception ex) when (BindingUnavailable(ex))
        {
            return EResult.k_EResultFail;
        }
        finally
        {
            if (message != IntPtr.Zero) SteamNetworkingMessage_t.Release(message);
        }
    }

    public bool TryLaneStatus(uint connection, out SteamNetConnectionRealTimeStatus_t status,
        SteamNetConnectionRealTimeLaneStatus_t[] lanes)
    {
        status = default;
        if (_sendMessages == null || lanes == null || lanes.Length < LaneCount) return false;
        try
        {
            var sockets = GetSocketsV012();
            if (sockets == IntPtr.Zero || ReadStatus(sockets, new HSteamNetConnection(connection),
                out status, LaneCount, out var block) != EResult.k_EResultOK) return false;
            lanes[0] = block.First.ToManaged();
            lanes[1] = block.Second.ToManaged();
            lanes[2] = block.Third.ToManaged();
            lanes[3] = block.Fourth.ToManaged();
            return true;
        }
        catch (Exception ex) when (BindingUnavailable(ex))
        {
            return false;
        }
    }

    // Byte offsets in the game's 64-bit v012 SteamNetworkingMessage_t. Only
    // write the three fields needed by SendMessages, never the entire object.
    private const int SizeOffset = 8, ConnectionOffset = 12, FlagsOffset = 196, LaneOffset = 208;
    private static bool CompatibleLayout() =>
        IntPtr.Size == 8 && Marshal.SizeOf<SteamNetworkingMessage_t>() == 216 &&
        Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_pData)).ToInt32() == 0 &&
        Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_cbSize)).ToInt32() == SizeOffset &&
        Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_conn)).ToInt32() == ConnectionOffset &&
        Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_nFlags)).ToInt32() == FlagsOffset &&
        Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_idxLane)).ToInt32() == LaneOffset &&
        Marshal.SizeOf<SteamNetConnectionRealTimeStatus_t>() == 120 &&
        Marshal.SizeOf<SteamNetConnectionRealTimeLaneStatus_t>() == Marshal.SizeOf<LaneRecord>() &&
        LaneFieldMatches(nameof(SteamNetConnectionRealTimeLaneStatus_t.m_cbPendingUnreliable), nameof(LaneRecord.PendingUnreliable)) &&
        LaneFieldMatches(nameof(SteamNetConnectionRealTimeLaneStatus_t.m_cbPendingReliable), nameof(LaneRecord.PendingReliable)) &&
        LaneFieldMatches(nameof(SteamNetConnectionRealTimeLaneStatus_t.m_cbSentUnackedReliable), nameof(LaneRecord.Unacked)) &&
        LaneFieldMatches(nameof(SteamNetConnectionRealTimeLaneStatus_t.m_usecQueueTime), nameof(LaneRecord.QueueTime)) &&
        Marshal.SizeOf<LaneBlock>() == LaneCount * 64;

    private static bool LaneFieldMatches(string steamField, string recordField) =>
        Marshal.OffsetOf<SteamNetConnectionRealTimeLaneStatus_t>(steamField) == Marshal.OffsetOf<LaneRecord>(recordField);

    // This Steamworks.NET build exposes only a ref to ONE non-blittable lane
    // (it has a managed reserved[] field). A four-lane call through that ref
    // would overrun the marshaller's temporary. Use the flat API with room for
    // all four native records, including their reserved tail.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct LaneRecord
    {
        [FieldOffset(0)] public int PendingUnreliable;
        [FieldOffset(4)] public int PendingReliable;
        [FieldOffset(8)] public int Unacked;
        [FieldOffset(16)] public SteamNetworkingMicroseconds QueueTime;

        public SteamNetConnectionRealTimeLaneStatus_t ToManaged() => new()
        {
            m_cbPendingUnreliable = PendingUnreliable,
            m_cbPendingReliable = PendingReliable,
            m_cbSentUnackedReliable = Unacked,
            m_usecQueueTime = QueueTime
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LaneBlock
    {
        public LaneRecord First, Second, Third, Fourth;
    }

    [DllImport("steam_api64", EntryPoint = "SteamAPI_SteamNetworkingSockets_SteamAPI_v012",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr GetSocketsV012();

    [DllImport("steam_api64", EntryPoint = "SteamAPI_ISteamNetworkingSockets_GetConnectionRealTimeStatus",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern EResult ReadStatus(IntPtr sockets, HSteamNetConnection connection,
        out SteamNetConnectionRealTimeStatus_t status, int count, out LaneBlock lanes);
}
