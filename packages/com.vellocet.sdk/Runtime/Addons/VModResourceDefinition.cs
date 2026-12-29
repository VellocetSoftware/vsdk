using Vertex.Contracts;

namespace Vellocet.Sdk.Addons
{
    public static class VModResourceDefinition
    {
        public const string TypeId = "vellocet.vmod";

        public static SdkResourceType Create()
        {
            return new SdkResourceType
            {
                Id = TypeId, Name = "VMod", Manifest = "mod.json", FilesProperty = "sourceFiles", Standalone = true,
                Template = new[]
                {
                    new SdkResourceTemplateFile
                    {
                        Path = "mod.json", Content = @"{
  ""id"": ""{{id}}"",
  ""name"": ""New VMod"",
  ""author"": ""Your name"",
  ""version"": ""1.0.0"",
  ""apiVersion"": 18,
  ""kind"": ""addon"",
  ""entryPoint"": ""Community.Main"",
  ""sourceFiles"": [""Main.cs""],
  ""dependencies"": [],
  ""enabled"": true,
  ""serverOnly"": true
}
"
                    },
                    new SdkResourceTemplateFile
                    {
                        Path = "Main.cs", Content = @"using Vellocet.VMod;

namespace Community
{
    public sealed class Main : IMod
    {
        private IModContext context;
        public void OnLoad(IModContext value)
        {
            context = value;
            context.Events.Subscribe(ModEventKind.MapReady, nameof(OnMapReady));
            context.Log.Write(""VMod loaded."");
        }
        public void OnMapReady(ModEvent signal)
        {
            context.Log.Write(""Map ready."");
        }
        public void OnUnload() { context = null; }
    }
}
"
                    }
                }
            };
        }
    }
}
