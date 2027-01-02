using Foyer;
using Foyer.Host;

// Every part this build has. Which of them run here, and where the rest are, is settings (Parts/ModuleSet.cs).
IModule[] catalogue =
[
    new Mise.Server.MiseModule(),
    new Potager.PotagerModule(),
    new Feeding.Module.FeedingModule(),
    new Prospera.Server.ProsperaModule(),
    new Tablinum.TablinumModule(),
#if STANDINS
    new Foyer.StandIns.Alpha(), new Foyer.StandIns.Beta(),
#endif
];

if (args is ["files", ..]) return await Foyer.Host.Files.FilesCommand.RunAsync(args[1..], Console.Out);

if (args is ["migrate" or "policies", ..]) return await Foyer.Host.Infrastructure.DatabaseCommand.RunAsync(args, catalogue, Console.Out);

var app = FoyerApp.Create(args, catalogue);
await app.StartFoyerAsync();
await app.WaitForShutdownAsync();
return 0;
