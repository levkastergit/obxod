using Lumen.Services;
using System.Text.Json;

var status = JsonDocument.Parse("""
{"BackendState":"Running","TailscaleIPs":["100.64.0.4"],"Peer":{
 "one":{"ID":"node1","TailscaleIPs":["100.64.0.5"],"Online":true,"ExitNodeOption":true},
 "two":{"ID":"node2","TailscaleIPs":["100.64.0.6"],"Online":false,"ExitNodeOption":true},
 "three":{"ID":"node3","TailscaleIPs":["100.64.0.7"],"Online":true,"ExitNodeOption":false}},
 "ExitNodeStatus":{"ID":"node1","Online":true}}
""").RootElement;
var state = VpnManager.Parse(status, JsonDocument.Parse("""{"ExitNodeID":"node1","AdvertiseRoutes":null}""").RootElement);
if (!state.Running || !state.Online || state.Server || state.Resolve("100.64.0.5") != "node1") throw new Exception();
foreach (var ip in new[] {"100.64.0.4", "100.64.0.6", "100.64.0.7", "100.64.0.8", "1.1.1.1", "localhost", "--help", ""})
{
    try { state.Resolve(ip); throw new Exception("Accepted " + ip); }
    catch (InvalidOperationException) {}
}
var server = VpnManager.Parse(status, JsonDocument.Parse("""{"ExitNodeID":"","AdvertiseRoutes":["::/0","0.0.0.0/0"]}""").RootElement);
if (!server.Server || server.Online) throw new Exception();
Console.WriteLine("Passed 10 VPN checks");
