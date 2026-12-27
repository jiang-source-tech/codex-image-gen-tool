// Load the packaged MCP implementation with a disposable, loopback-only store.
using System;
using System.IO;

class TestHost
{
    public static int Main(string[] args)
    {
        var store = new ChannelStore(Path.GetFullPath("channels.json"));
        var settings = new ChannelSettings { Active = "A" };
        foreach (var name in new[] { "A", "B", "C", "D", "E" })
            settings.Channels.Add(new Channel {
                Name = name, Model = name == "D" ? "other" : "test",
                BaseUrl = "http://127.0.0.1:" + int.Parse(args[0]) + "/" + name,
                SupportsReferenceImages = name != "C", SupportsGeneration = name != "E",
                EncryptedKey = ChannelStore.Protect("fixture-" + name)
            });
        store.Save(settings);
        return ImageMcp.Run(store);
    }
}
