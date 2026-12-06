# Capture

Part of the [architecture reference](../ARCHITECTURE.md). The step-by-step internals (filters, nft chains, rights) are
kept in one place, [STATUS.md → How capture works](../STATUS.md#how-capture-works); this page explains how the pieces
fit and what each class is for.

Both captures implement `ITrafficCapture` (`src/Sluice.Core/Interception/ITrafficCapture.cs`): `Start()` (throws
`InvalidOperationException` with a readable reason), `NeedsRestartFor(profile)` (true when the UDP mode needs a
different filter), the `RelayUnreachable` event, and `DisposeAsync()` to stop. They are created by
`IPlatformServices.CreateCapture(engine)` ([platforms.md](platforms.md)) and owned by `EngineHost` (desktop) or the CLI.

They follow the same model:

1. See the **first packet of each new outbound flow** and nothing after it for flows left alone.
2. Find the owning **PID** and executable, then ask `RoutingEngine.Classify`.
3. Steer connections to handle into a local **`TransparentInbound` relay**, remembering each one's original destination
   in an `IRedirectTable`.
4. Answer **DNS** for faked names (`DnsRedirector`, `FakeIpPool`, `DnsResolver`; see
   [engine.md](engine.md#dns-and-fake-ips)), and restore/save `fake-dns.json`.
5. **Never touch Sluice's own traffic**, and **fail open**: if Sluice stops or crashes, traffic flows normally.

| | Windows | Linux |
|---|---|---|
| Class | `Interceptor` (`src/Sluice.Platform.Windows/Capture/`, since #53) | `LinuxCapture` (`src/Sluice.Platform.Linux/Capture/`) |
| Packet source | WinDivert driver (`WinDivertNative`): a socket-layer sniff handle (PIDs) and a network-layer handle (packets) | nftables table `inet sluice` (`NftRules`) queueing first SYNs to NFQUEUE 1473, read by `NfQueue` (raw netlink, `Native/Libc.cs`) |
| PID | WinDivert socket events (`processId`; waits up to 3 ms for the event), else iphlpapi (`ProcessLookup`) | `LinuxProcessLookup`: the socket's inode and uid from the kernel's socket diagnostics (`SockDiag`, `NETLINK_SOCK_DIAG`; `/proc/net` if unavailable), the process from a cache or `/proc/<pid>/fd` (the socket owner's newest processes first) |
| Steering to the relay | **Reflection**: `PacketReflector` rewrites the packets of a redirected flow and reinjects them inbound, in both directions, for the whole connection | **Mark + REDIRECT**: the verdict sets mark `0x5C1CE`; nftables' nat chain redirects marked SYNs to the relay port; the kernel does the rest |
| Original destination | `PacketReflector` flow table, keyed by (remote address, app port) | `LinuxCapture.FlowTable` over `FlowRecords`, keyed by (app endpoint, original destination); the relay looks the connection up in conntrack (`Conntrack`) by the reply tuple, so a source port renumbered after a clash still finds its record |
| DNS | `DnsRedirector.TryAnswer` on captured UDP/53 packets; an answer is injected, the query dropped. Unfaked queries pass | nftables redirects UDP/53 to `LinuxDnsServer` (127.0.0.1:P and [::1]:P); unfaked queries are forwarded to the real upstreams (`UpstreamServers`, skipping loopback stubs) |
| UDP | `WinDivertUdp` hands each captured packet to `UdpFlows` (#53) and injects the replies. In "let it go direct" (`UdpMode.Bypass`) the main filter takes only DNS and UDP to the placeholder range, which `UdpFlows` sends direct by name (#208) | taken flows are marked, routed back in through `lo` and handed by `tproxy` to `TransparentUdp`, then `UdpFlows` (#60) |
| Self-exclusion | filters skip Sluice's PID; helpers by PID in `Classify` | Sluice switches to a private group (`SluiceGroup.Pick`, `setresgid`) inherited by helpers; nftables skips `meta skgid` |
| Fail-open | WinDivert handles close with the process; packets with errors are re-sent unchanged | `queue … bypass`; on stop or start failure the table is removed first (`Cleanup`) |
| Rights | administrator (`Environment.IsPrivilegedProcess`) | root, or `CAP_NET_ADMIN` + `CAP_SETGID`, passed on by the launcher that holds them (setcap); `NftRules` raises `CAP_NET_ADMIN` as an ambient capability so the `nft` child keeps it, and lowers it once `nft` has started (#99) |

## Windows: `Interceptor`

```
  WinDivert socket layer (sniff) ──CONNECT events──▶ _socketPids (local port, remote) → PID
  WinDivert network layer, main handle ── new SYNs, relay port, fake range, UDP ──▶ NetworkLoop (own thread) → HandlePacket
  WinDivert network layer, followers' handle ── later packets to redirected real addresses ──▶ NetworkLoop (own thread)
        ├─ UDP: DnsRedirector.TryAnswer → inject reply ;  else WinDivertUdp.ProcessOutbound (UdpFlows) → drop or re-send
        └─ TCP: PacketReflector.ProcessOutbound
               ├─ first SYN of a new flow → Defer: copy queued ──▶ DecisionLoop (4 worker threads)
               │       └─ CompleteDeferred → Interceptor.Decide(local, remote) → redirect? (Classify) → send
               │             (IPv6 on a route Core marked: TryRefuse injects a TCP reset instead of sending the SYN)
               ├─ repeated SYN while its decision is pending → Drop (the app retransmits it)
               └─ redirected flow → rewrite + reinject inbound to TransparentInbound ([::]:random)
```

- **Narrow filters** (`CaptureFilter`): only packets Sluice may rewrite are captured; direct traffic and the tunnel
  helpers' own connections never reach user mode. The two filters never match the same packet (followers exclude SYNs
  and the relay port; fake addresses are never followed). `Decide` calls `Follow(remote)` for a redirected real address,
  which reopens the followers' handle (alternating priorities 1 and 2, new handle first, old one shut down for
  receiving, drained and closed by its own thread) before the SYN is sent on. `SweepLoop` calls `PruneFollowed`
  (addresses with no redirected flow, added over a minute ago). Details: [STATUS.md](../STATUS.md#how-capture-works).
- **Decisions off the packet thread** (`PacketReflector.DeferDecisions`): process lookup and rules can take
  milliseconds, so a new flow's first SYN is handed to one of 4 `DecisionLoop` threads and every other packet keeps
  moving. If a decision throws, the SYN goes out unchanged. A decision pending for more than 5 s is treated as lost.
- **WinDivert queue** at its maximum (16384 packets / 32 MB, `WinDivertNative.QueueLengthMax` / `QueueSizeMax`)
  instead of the default 4096 / 4 MB, so a burst while Sluice is busy isn't dropped.
- **Timing counters** (`LatencyStats`): queue wait (WinDivert's capture timestamp to Sluice reading the packet),
  handling time per packet, decision time per new connection, and whether the owner came from the socket event or the
  TCP table. Logged every 5 s at Verbose and once as a summary when capture stops. Measurements and what limits speed:
  [windows/FIXES.md §3](../windows/FIXES.md#3-windows-capture-seemed-slower-than-the-socks-listener--fixed).
- Log strings for each connection are built only when the log level shows them.
- **IPv6 fallback** ([core FIXES §6](../core/FIXES.md), #31): a SYN to a real IPv6 address whose rule sends it
  through a tunnel or chain that Core marked (`RoutingEngine.Ipv6Fallback.ShouldRefuse(route)`, see
  [engine.md](engine.md#ipv6-fallback-engineipv6fallbackcs)) is neither redirected nor sent on: Sluice injects a
  reset (RST+ACK acknowledging the SYN, `BuildSynReset`) back to the app. Windows retries a connect() that got a reset,
  and the reflector passes those retries as an already decided flow, so `TryRefuse` answers every SYN of a refused flow
  (on the decision worker and on the packet thread) for 30 s; connect() fails with "connection refused" after about
  2 s and the app uses IPv4. Without that, the retries would go out directly. Windows never marks a route.

- `Decide` never redirects Sluice's own PID or DNS over TCP to a real server; always redirects fake IPs; skips
  connections with no PID unless `ProcessServices`; otherwise redirects anything that is not Direct (or everything with
  `HandleDirectConnections`).
- **Firewall detection:** reflected packets arrive at the relay as *incoming* connections, which Windows Firewall may
  drop. `SweepLoop` (every 5 s) checks: at least 3 flows redirected, 8 s since start, and the relay accepted none →
  log an error and raise `RelayUnreachable` once. The desktop app shows a banner with an "Allow" button that runs
  `EngineHost.AllowThroughFirewall` (a `netsh advfirewall` rule for this executable), only when the user presses it.
- `WarnAboutConflicts` logs when another traffic redirector is running (it would capture connections before WinDivert).
- `SweepLoop` also saves fake IPs, expires idle reflector flows (10 min) and UDP flows (60 s), and logs counters at Debug.
  A reflector flow whose relay connection is still open is never expired, however long it is quiet (#227):
  `TransparentInbound` takes `IRedirectTable.Hold` for each connection it serves and releases it when the connection
  closes; the flow is then expired once the closing packets are idle.
- Stopping (`DisposeAsync`) shuts all handles, joins the threads, stops the relay and `WinDivertUdp`, saves fake IPs, removes
  `HostResolver`, and flushes the OS DNS cache if fakes were handed out.

## Linux: `LinuxCapture`

```
  nftables  queue_new (output, mangle) ── first SYN / new UDP flow ──▶ NFQUEUE 1473 ──▶ NfQueue.Receive (own thread)
            (UDP set to go direct: new UDP flows to 198.18.0.0/15 only)
                                                                                         │ VerdictWorkers.Post
                                                     bounded hand-off (1024) ── full ──▶ accept unmarked at once
                                                                                         │
            LinuxCapture.Decide (4 worker threads) ── TCP: DecideTcp → accept with mark 0x5C1CE or 0x5C1CF, or plain accept
                                                   └─ UDP: DecideUdp → accept, drop, or accept with mark 0x5C1D0 (cached 30 s)
  nftables  to_sluice (nat output, -100) ── mark 0x5C1CE ──▶ redirect to relay port
                                         └─ UDP/53 ─────────▶ redirect to LinuxDnsServer port
  nftables  refuse (filter output) ── mark 0x5C1CF ──▶ reject with tcp reset
  nftables  udp_mark (route output) ── mark 0x5C1D0 → ct mark (first packet); ct mark → mark (later packets, rerouted)
  ip rule   fwmark 0x5C1D0 lookup 1473 ── table 1473: local default dev lo ──▶ back in through lo
  nftables  udp_tproxy (prerouting) ── mark 0x5C1D0 ──▶ tproxy to TransparentUdp's port (IPv4 and IPv6 sockets)
            TransparentUdp (IP_RECVORIGDSTADDR) → UdpFlows.Handle → tunnel / Direct by name
            replies: UdpFlows → IDatagramSender → a transparent socket bound to the original destination → the app
```

- **UDP tproxy** (#60): a flow is taken when its rule sends it through a tunnel that carries UDP, or when it is Direct
  to a placeholder (which can't go out as it is; `UdpFlows` sends it by name). `PolicyRoutes` adds the rule and route
  over rtnetlink (IPv4 and IPv6; priority and table 1473) at start and removes them on stop and on an exit signal; a
  start first removes any an earlier run left. If the transparent socket or the routes can't be set up (no tproxy in
  the kernel), capture starts anyway and those flows are dropped, as before. Any IPv6 failure only leaves IPv6 out:
  what was added for it is removed again, IPv4 keeps its rule and route, and IPv6 flows Sluice would take are dropped
  instead (`LinuxCapture.CanTake`), since marked without a route they would go out past the tunnel (#216). With UDP
  set to go direct (`Bypass`, #209) `queue_new` queues only new UDP flows to the placeholder range
  (`NftRules.PlaceholderRange`, from `LinuxCapture.UdpRules`), so only Direct-by-name flows are taken and all other
  UDP is never touched; without the transparent socket no UDP is queued in that mode, as before #209. Sluice's sockets
  (the replies, `UdpFlows`' Direct sockets, tunnel helpers) carry its group, so the rules never mark them. Known
  limit: a flow already marked stays taken until its conntrack entry expires, so after a profile change that makes it
  Direct its datagrams are dropped until it is idle.

- **IPv6 fallback** ([core FIXES §6](../core/FIXES.md), #30): a SYN to a real IPv6 address whose rule sends it
  through a tunnel or chain that Core marked (`RoutingEngine.Ipv6Fallback.ShouldRefuse(route)`, see
  [engine.md](engine.md#ipv6-fallback-engineipv6fallbackcs)) gets mark `0x5C1CF`, and the `refuse` chain answers it
  with a TCP reset, so the app's connect() fails at once and Happy Eyeballs uses IPv4. Linux never marks a route.

- `StartCore` order matters: restore fake IPs, check rights and `nft`, switch to the private group, start
  `DnsResolver` (upstreams from `LinuxDnsServer.UpstreamServers`) and `LinuxDnsServer`, start the relay, open the queue,
  apply the nft rules, start the queue thread and the sweeper, flush systemd-resolved (`resolvectl flush-caches`).
  Any failure runs `Cleanup`, which removes the nft table before anything else. Without IPv6 (not in the kernel, or
  disabled by sysctl, which removes `::1`), the DNS server, the relay and the transparent UDP socket listen on IPv4
  only, and capture starts as usual (#216).
- **Decisions off the packet thread** (`VerdictWorkers`, #83): the NFQUEUE thread only receives and hands packets to 4
  worker threads, so a slow decision (a program Sluice hasn't seen yet) doesn't hold up other programs' new connections.
  Verdicts go out by packet id in any order (`NfQueue.Verdict` is safe from several threads). When the hand-off is full,
  the packet is accepted unmarked at once (it goes direct, uncaptured) and one log line says so; the stats line counts
  them. The same flow decided twice at once (a retransmitted SYN) gets the same decision and logs once. `Cleanup` stops
  the receive thread, then the workers (queued packets get their verdicts), then closes the socket; a verdict after
  that is dropped quietly.
- `RelayUnreachable` is never raised: no firewall stands between a local REDIRECT and a loopback relay.
- The nft script is normalised to LF line endings (a CRLF checkout once broke capture), and chain names avoid nft
  keywords.
- Known limits (DNS without a non-loopback upstream, `/proc` scan cost, root GUIs):
  [linux/FIXES.md §1](../linux/FIXES.md#1-linux-capture-limitations).
