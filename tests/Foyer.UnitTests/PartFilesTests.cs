using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace Foyer.UnitTests;

public class PartFilesTests
{
    /// <summary>A phone fetches a part's files again when this changes, so it has to be made from all of them.</summary>
    [Fact]
    public void A_parts_mark_is_made_from_every_file_it_has()
    {
        string With(params (string, string)[] files)
        {
            var part = new Files(files);
            return new Assets(new ModuleSet([part], new ConfigurationBuilder().Build())).PartHash(part.Info);
        }

        var before = With(("css/a.css", "1"), ("js/deep/b.js", "2"));
        Assert.Equal(before, With(("css/a.css", "1"), ("js/deep/b.js", "2")));
        Assert.NotEqual(before, With(("css/a.css", "1"), ("js/deep/b.js", "3")));
        Assert.NotEqual(before, With(("css/a.css", "1")));

        // And from the files as they're really built in.
        var alpha = new Alpha();
        Assert.NotEqual(With(), new Assets(new ModuleSet([alpha], new ConfigurationBuilder().Build())).PartHash(alpha.Info));
    }

    private sealed class Files((string Path, string Text)[] files) : IModule
    {
        private readonly string root = Write(files);
        public ModuleInfo Info { get; } = new("gamma", "Gamma", "", "", "", [], []);
        public IFileProvider Assets => new PhysicalFileProvider(root);
        public void AddServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services, IConfiguration configuration) { }
        public void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routes) { }

        private static string Write((string Path, string Text)[] files)
        {
            var root = Directory.CreateTempSubdirectory("foyer").FullName;
            foreach (var (path, text) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
                File.WriteAllText(Path.Combine(root, path), text);
            }

            return root;
        }
    }
}
