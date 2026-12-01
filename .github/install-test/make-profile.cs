// The profile the release install test (#292) captures with: curl through a SOCKS5 tunnel on 127.0.0.1:1080, names
// looked up through the tunnel, everything else direct. No password, so the installed CLI opens it as it is.
// Usage (.NET 10 SDK): dotnet run .github/install-test/make-profile.cs -- install-test.sluice
#:project ../../src/Sluice.Core/Sluice.Core.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
using Sluice.Core.Profiles;

var p = Profile.CreateDefault();
p.Tunnels.Add(new Tunnel { Id = 100, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = 1080, Label = "install test" });
p.Rules.Insert(0, new Rule { Name = "curl through the test tunnel", Applications = "curl; curl.exe", Action = RuleAction.ViaTunnel(100) });
p.Options.Resolve.ViaProxy = true;
SluiceProfileSerializer.Save(p, args[0]);
Console.WriteLine("saved " + args[0]);
