# Known bugs: Core

Bugs and limits whose fix belongs to the **Core** area ([CONTRIBUTING.md → Areas](../CONTRIBUTING.md#areas)). The other
areas: [Linux](../linux/FIXES.md), [Windows](../windows/FIXES.md), [UI](../ui/FIXES.md).

Each entry: what was seen, why, what to do, and when it counts as fixed, with the GitHub issue that tracks it.
Priorities: **high** = breaks normal use. An entry is kept after the fix, marked **fixed**, when its cause or evidence
is worth keeping.

## 1. sing-box output logged at the wrong level

`SingBoxSession.cs` logs every helper line at Normal, so sing-box `ERROR[…]` lines show as INFO and are long and
repetitive. **To do:** parse sing-box's level prefix and map it to `LogLevel`; raw helper lines only at Verbose; at
Normal, one short line per distinct error, repeats collapsed.

## 2. Tests that depend on the developer machine

- `HappyEyeballsTests.DeadFirstAddress_DoesNotDelayTheWorkingOne` fails whenever a Sluice capture is running on the same
  machine (the relay accepts every connection). Make the test detect that and skip.
- A `Sluice.Cli.exe` built from source has no Windows Firewall allow rule on Private networks, so CLI capture tests fail
  there (the installer adds one for its own copy, #64). Give the CLI `--allow-firewall` like the app's banner
  (`EngineHost.AllowThroughFirewall`), or document it.
- `scripts/linux/test-socks5.py` relays no data on Windows (fine for its Linux job). On Windows use
  `Sluice.Cli --socks 127.0.0.1:<port>` as the stand-in tunnel.
- Any test making real connections misbehaves while a capture runs on the same machine (fake DNS and routing apply to
  the test's helpers too).
- **Live sing-box tests are timing-sensitive under load:** in a full `dotnet test` run, 1–3 of them (different ones each
  time, e.g. `Udp_EchoThroughTunnel(vless-grpc)`, `Hysteria2WithObfs`, `Checker_WorksThroughSingBox…`,
  `Udp_EchoThroughTunnel(ss)`, `Lifecycle_IdleStop_ThenRestartOnUse`, `BusyTunnel_FailedCheck_IsNotRestarted`) sometimes
  fail, often at start-up with "the tunnel started but no test connection through it worked", while
  `--filter FullyQualifiedName~LiveSingBoxTests` passes on its own. **Fixed** (#41, 2026-12-07): the main cause was
  the test server's port for Shadowsocks, which sing-box listens on for TCP *and* UDP: it was only checked free for
  TCP, and Windows reserves UDP port ranges for Hyper-V and WSL (`netsh int ipv4 show excludedportrange udp`) that TCP
  doesn't share, so the server sometimes exited at start ("bind: … forbidden by its access permissions") and every
  test of that run failed. The port is now checked free for both. The live class also runs on its own
  (`[Collection]` with `DisableParallelization`), the set-up waits up to 15 s for every TCP inbound, and a server that
  doesn't start fails with its own output. Five full `Sluice.Windows.slnf` runs in a row then had no live failure.
- **On Linux, 13 of 276 tests failed** (real machine, Ubuntu 26.04; every Linux test passed):
  - 12 assumed Windows ([issue #2](https://github.com/ZaidX88/sluice/issues/2), **fixed**): DPAPI modes, `C:\…\*.exe`
    application paths, `EngineTests.LoopPrevention_LocalProxyHostGoesDirect` (starts `powershell.exe`) and
    `EngineTests.ApplicationRule_MatchesThisTestProcess`. They moved to `tests/Sluice.Tests.Windows` when the tests were
    split by platform (#18, #19), so they no longer run on Linux. Linux versions of them are Linux work
    ([linux/WORK.md](../linux/WORK.md)); the Linux process lookup is `LinuxPlatform.ProcessLookup`, set through
    `PlatformServices.Use` (`OnAppStart` does nothing on Linux).
  - `RelayTests.SlowApp_DoesNotBlockUpstream_OnlyWithElasticBuffer(8 MB, 4 MB, drained)` fails every run, also alone
    ([issue #3](https://github.com/ZaidX88/sluice/issues/3)). The Linux investigation (#32, closed) found that the
    relay is fine: `RelayTests.PairAsync` shrinks the socket buffers to 16 KB *after* connecting, which makes Linux drop
    loopback segments (`TcpExtTCPRcvQDrop`), so the sender stalls; with the same sizes set before connecting, the 4 MB
    drains in 0.02 s. **Fixed** (#33, 2026-12-07, test only): `PairAsync` sets the sizes on the listener and the
    connecting socket before connecting. On WSL2 Ubuntu 24.04 (kernel 6.6) the 4 MB case went from failing every run
    (3 s stall) to passing in 24–77 ms; the `expectDrained: false` case still blocks without the elastic buffer.

## 3. Health check restarts a busy tunnel — fixed

**Seen:** during a speed test Sluice restarted a working tunnel, resetting every connection through it.

**Why:** the periodic check opens a new connection through the tunnel within `TunnelBackends.ProbeTimeout` (6 s, 3 s per
test target). Through a saturated SSH tunnel opening a new channel takes longer, so two checks failed in a row.

**Fix:** a failed check is ignored while the tunnel delivered data within `TunnelBackends.BusyGrace` (10 s); the relay
calls `TunnelBackends.NoteData` as data arrives. Live test: `BusyTunnel_FailedCheck_IsNotRestarted`. Widened in #362:
a restart also needs `StallTime` (30 s) with no new connection and no working check, and `BusyGrace` applies to scheduled
checks only (see §3a, #379).

## 3a. Health checks restart a slow but working tunnel on a weak link — fixed (#362)

**Seen:** on a weak mobile link (a phone's hotspot) an SSH tunnel kept disconnecting and reconnecting, up to 50 times
a day, while an SSH client on the phone, on the same link and server, stayed connected.

**Why:** a check allowed 3 s per test target; one connection that got no answer for 20 s started an urgent check, and
one failed urgent check with no data in the last 10 s restarted the session, resetting every connection and logging in
again over the same bad link. During the reconnect the hotspot's DNS often did not answer for the server's name, and
after 5 failed attempts Sluice gave up.

**Fix:** restart only after `StallTime` (60 s) with nothing through the tunnel; check timeout adapts to the link (up to
30 s); an urgent check needs two different targets failing; the replaced session drains for 90 s; the server's last good
address is used when its name cannot be resolved; only a refused login stops the retries. Tests:
`TunnelHealthTests`, `SlowTunnel_FailedChecks_WithinStallTime_AreNotRestarted`,
`OneSlowTarget_DoesNotStartAnUrgentCheck_TwoDo`, `ReplacedSession_Drains_ThenCloses`.

**Follow-up (#379, 2026-12-17):** in daily use the tunnel then stalled for minutes. Every second SSH session (#369, and
the 90 s drain) made new channels through both sessions hang; data trickling over old channels kept a stuck session
past 5 failed checks; and a check could pass after ~45 s while apps gave up at 20 s. On a good link, though, two
sessions halved request times (live A/B, p50 1.4 s vs 3 s), so the pool stays at 2 and **backs off** to one session
for 30 min (`FailedSessionWait`) when an extra session fails or dies, or an urgent check fails while one is open.
Also `DrainTime` 0, `StallTime` 30 s counting only new connections (`NoteOpened`) and working checks, `BusyGrace`
(10 s) for scheduled checks only, `ProbeTimeoutMax` 12 s. Tests:
`UrgentCheck_FailsWhileOldConnectionsCarryData_Restarts`, `A_failed_extra_session_keeps_the_tunnel_to_one_for_a_while`,
`Backing_off_ends_after_its_wait`.

## 4. Browsers' own Secure DNS bypasses Sluice's DNS — owner's decision

**Seen:** when captured, almost all of a Chromium-based browser's connections reach Sluice as bare IPs; through the
SOCKS listener the same browser sends hostnames.

**Why** (most likely): without a proxy, the browser resolves names itself with DNS over HTTPS ("Secure DNS"), so
Sluice's fake DNS never sees them. Hostname rules then don't match that browser's traffic, and its name lookups go
through the tunnel as ordinary HTTPS.

**Options** (the owner's choice, not decided): document that browsers' Secure DNS should be turned off while capturing;
or have Sluice block or redirect well-known DoH endpoints so browsers fall back to the system resolver.

## 5. DNS settings changed while capture runs are ignored until capture restarts — fixed

**Seen** (Linux, real machine; [issue #5](https://github.com/ZaidX88/sluice/issues/5)): turning on "Resolve hostnames
through the tunnel" (or leak prevention, the local-names list, "block non-A queries") while capture runs has no effect:
the switch shows on, but DNS answers stay real until capture is stopped and started again.

**Why** (confirmed in the code): both captures cache the `DnsPolicy` and rebuild it only when the engine's profile is a
different object (`ReferenceEquals` in `Interceptor.CurrentPolicy` and `LinuxCapture.CurrentPolicy`). The Settings page
edits `Profile.Options` in place and `EngineHost.CommitProfileEdit` → `RoutingEngine.Reload(Profile)` passes the same
object, so the old policy stays. `NeedsRestartFor` doesn't cover DNS settings either.

**Fix, Windows** (issue #5): `Dns/DnsPolicyCache` rebuilds the policy when the setting *values*
change (`DnsPolicyCache.Settings`: via-tunnel, leak prevention, only-from-list, block non-A, exclusion list) and raises
`Changed`. `Interceptor` uses it for every DNS query and also checks it every 5 s in `SweepLoop`, because apps holding
cached answers may not ask again; on a change it logs "Name resolution through tunnels is now ON/OFF" and flushes the
Windows DNS cache (off the packet thread). Tests: `DnsPolicyCacheTests`. Checked live: with capture running, switching
the setting off gave real addresses for names cached as fake a moment before; switching it on gave 198.18.x addresses
again within 5 s, and pages loaded through them.

**Fix, Linux** (PR #13, issue #12): `LinuxCapture` uses the same Core `DnsPolicyCache`, checks it once a second (names
in systemd-resolved's cache never reach Sluice), logs the same lines as Windows and runs `resolvectl flush-caches` on a
change. Checked live on Ubuntu 26.04: lookups switched between real and 198.18.x addresses within a second, without a
capture restart. (PR #13 first used a copy of the cache in the Linux module; it was replaced by the Core one.)

**Fixed when:** switching "Resolve hostnames through the tunnel" on during capture makes the next lookup return a
198.18.x address, and switching it off returns real addresses, on both OSes, without restarting capture. Passes on
both.

## 6. IPv6 destinations fail through a tunnel whose server has no IPv6 — fixed

**Seen** ([issue #4](https://github.com/ZaidX88/sluice/issues/4)): with capture on and an SSH tunnel through sing-box,
connections to IPv6 addresses fail ("ssh: rejected: connect failed", then "SOCKS5: general SOCKS server failure") when
the SSH server has no IPv6. Seen for apps that resolved names before capture started (so they hold real IPv6 addresses,
not 198.18.x placeholders) and with fake DNS off. With "Resolve hostnames through the tunnel" on, new lookups get IPv4
placeholders and work.

**Why:** a bare IPv6 destination can only be opened by the tunnel server as IPv6; Sluice has no hostname to retry over
IPv4, and the app's own fallback (Happy Eyeballs) costs a round trip through the tunnel per attempt.

**Options:** reset such connections quickly so the app falls back at once; remember per tunnel that IPv6 targets fail
and refuse them immediately for a while; at least document it as a limit of tunnels without IPv6. Either way, flushing
the system DNS cache when capture starts (already done on Windows) reduces how often apps hold real addresses.

**Fixed when:** with an IPv4-only tunnel, an app holding an IPv6 address for a dual-stack site reaches it over IPv4
without a visible delay, or the limit is documented in QUICKSTART.

**Parts:** #29 (Core: shared IPv6 fallback tracker with a narrow trigger) first; then #30 (Linux, PR #22) and #31
(Windows), both blocked by #29.

**Core part done (#29):** `RoutingEngine.Ipv6Fallback` marks a tunnel or chain route for 10 minutes when connections
to at least 2 different IPv6 addresses failed before they opened with a SOCKS5 "general failure" / "network
unreachable" / "host unreachable" reply within 60 s, while the same route opened an IPv4 or hostname connection in
that time and no IPv6 one. sing-box and SSH.NET report the SSH "connect failed" of this issue as a general failure,
so the reply code alone can't be narrower. The captures ask `ShouldRefuse(route)` for each new IPv6 flow; see
[engine.md](../architecture/engine.md#ipv6-fallback-engineipv6fallbackcs).

**Linux part done (#30, PR #22):** `LinuxCapture` gives a new SYN to a real IPv6 address on a marked route the mark
`0x5C1CF`, and the nft chain `refuse` answers it with a TCP reset, so the app's connect() fails at once and it uses
IPv4. Checked live on Ubuntu with an IPv4-only SSH tunnel.

**Windows part done (#31):** `Interceptor.Decide` asks the same question for a new SYN to a real IPv6 address; while
the route is marked, the SYN is neither redirected nor sent on, and Sluice injects a TCP reset (RST+ACK acknowledging
the SYN, `Interceptor.BuildSynReset`) back to the app. Windows retries a connect() that got a reset, so every SYN of a
refused flow is answered for 30 s, and connect() fails with "connection refused" after about 2 s (as for a closed
port on Windows), then the app uses IPv4. Checked live on Windows 11 with a local IPv4-only test tunnel and a temporary
IPv6 route: two IPv6 failures marked the route, the next IPv6 connect was refused after 2.1 s, and IPv4 kept working.

## 7. Building on Linux needed `EnableWindowsTargeting` — fixed

**Seen** ([issue #1](https://github.com/ZaidX88/sluice/issues/1)): on Linux, `dotnet build src/Sluice.Desktop -f
net10.0`, `dotnet build src/Sluice.Cli` and `dotnet test tests/Sluice.Tests` fail at restore with NETSDK1100.

**Why:** `-f net10.0` limits the build, not the restore. `Sluice.Desktop` targets `net10.0-windows10.0.19041.0;net10.0`,
and restore also restores the Windows target and its reference to `Sluice.Platform.Windows`.

**Fix:** `Directory.Build.props` at the repository root sets `<EnableWindowsTargeting>true</EnableWindowsTargeting>`
for every project. It only allows restoring Windows targets; it doesn't change what gets built. The test filter
`Sluice.Linux.slnf` (issue #18) never needed it. `out/`, where the docs put build output, is now in `.gitignore`
([issue #6](https://github.com/ZaidX88/sluice/issues/6)).

**Fixed when:** the commands in `AGENTS.md`, `CONTRIBUTING.md` and `linux/BUILD.md` work as written on Linux. Builds on
Windows unchanged; still to be confirmed on a Linux machine.

## 8. Fake-DNS state in the current folder on a fresh Linux account — fixed

**Seen** ([issue #115](https://github.com/ZaidX88/sluice/issues/115), found testing #40): on Linux,
`Environment.GetFolderPath(ApplicationData)` returns `""` while `~/.config` doesn't exist, so
`FakeIpPool.DefaultStatePath` became the relative `Sluice/fake-dns.json`, and capture kept its fake-address mappings in
whatever folder Sluice was started from.

**Fixed:** `DefaultStatePath` asks with `SpecialFolderOption.DoNotVerify`, as `AppSettings.Folder` does since #40. Checked
in WSL with a fresh home: the old call gave `Sluice/fake-dns.json`, the new one `<home>/.config/Sluice/fake-dns.json`.
`HelperConfigFolder` isn't affected (XDG variables or the home folder).

