using System.Text;

namespace LinkRoom.Core;

internal static class RoomTrafficPolicy
{
    // EasyTier 2.6.4 acl.proto: Inbound=1, Outbound=2, TCP=1, UDP=2, Any=5, Allow=1, Drop=2.
    internal static void Append(StringBuilder sb, AdvancedOptions settings, bool locked)
    {
        // LAN mode is an explicit, administrator-authorized general virtual LAN.
        if (settings.UseLanMode && !locked) return;
        Chain("room_inbound", 1);
        if (settings.UseLanMode) Rule("member_lan", 5, null);
        else if (settings.IsHostMode)
        {
            Rule("room_chat", 1, 15889);
            if (settings.GamePortHint is int port)
            {
                if (!GameForwardTarget.IsGamePort(port) || port == settings.ListenerPort ||
                    (settings.EnableSocks5 && port == settings.Socks5Port))
                    throw new ArgumentException("请选择独立的游戏端口，不能使用管理、代理或引擎监听端口。");
                Rule("game_tcp", 1, port); Rule("game_udp", 2, port);
            }
        }
        if (!settings.UseLanMode)
        {
            // Return traffic for a locally initiated connection is not an unsolicited service.
            Chain("room_outbound", 2);
            Rule("outbound_member", 5, null);
        }

        void Chain(string name, int type)
        {
            sb.AppendLine("[[acl.acl_v1.chains]]");
            sb.AppendLine($"name = \"{name}\""); sb.AppendLine($"chain_type = {type}");
            sb.AppendLine("enabled = true"); sb.AppendLine("default_action = 2");
        }
        void Rule(string name, int protocol, int? port)
        {
            sb.AppendLine("[[acl.acl_v1.chains.rules]]"); sb.AppendLine($"name = \"{name}\"");
            sb.AppendLine("priority = 1000"); sb.AppendLine("action = 1");
            sb.AppendLine($"protocol = {protocol}"); sb.AppendLine("stateful = true");
            if (port.HasValue) sb.AppendLine($"ports = [\"{port.Value}\"]");
            if (locked)
            {
                sb.AppendLine("source_groups = [\"room-owner\"]");
                sb.AppendLine("destination_groups = [\"room-owner\"]");
            }
            sb.AppendLine("enabled = true");
        }
    }
}
