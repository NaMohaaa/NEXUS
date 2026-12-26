// Makes the icons of the apps on the shelf of "Get apps" out of the makers' own pictures: the same size and margins as the icons in
// the library, and round corners for pictures that fill their square. Writes src\Nexus.App\Assets\apps\<WinGet id>.png.
// Run it in the root folder of the project: dotnet run tools\make-app-icons.cs -- <folder with <WinGet id>.png or .jpg>
#:property PublishAot=false
#:property TargetFramework=net10.0-windows10.0.26100.0
#:project ../src/Nexus.Windows/Nexus.Windows.csproj
using Nexus.Windows.Icons;

const int Side = 96; // shown at 40, sharp up to 240 %

var target = Path.Combine("src", "Nexus.App", "Assets", "apps");
if (!Directory.Exists(Path.Combine("src", "Nexus.App", "Assets"))) throw new DirectoryNotFoundException("Run this in the root folder of the project.");
Directory.CreateDirectory(target);
foreach (var file in Directory.GetFiles(args[0]).Where(f => Path.GetExtension(f) is ".png" or ".jpg"))
{
    var picture = ImageDecoder.Decode(File.ReadAllBytes(file));
    if (IsFull(picture)) Round(picture);
    var icon = IconComposer.Compose(picture, Side) ?? throw new InvalidDataException(file + " is empty.");
    File.WriteAllBytes(Path.Combine(target, Path.GetFileNameWithoutExtension(file) + ".png"), PngWriter.Encode(icon));
}

static bool IsFull(PixelImage p) => new[] { (0, 0), (p.Width - 1, 0), (0, p.Height - 1), (p.Width - 1, p.Height - 1) }.All(c => p.Pixels[(c.Item2 * p.Width + c.Item1) * 4 + 3] > 250);

static void Round(PixelImage p)
{
    var radius = Math.Min(p.Width, p.Height) * 0.2;
    for (var y = 0; y < p.Height; y++)
        for (var x = 0; x < p.Width; x++)
        {
            double dx = Math.Max(radius - (x + 0.5), x + 0.5 - (p.Width - radius)), dy = Math.Max(radius - (y + 0.5), y + 0.5 - (p.Height - radius));
            if (dx <= 0 || dy <= 0) continue;
            var there = Math.Clamp(radius - Math.Sqrt(dx * dx + dy * dy) + 0.5, 0, 1);
            var at = (y * p.Width + x) * 4;
            for (var c = 0; c < 4; c++) p.Pixels[at + c] = (byte)Math.Round(p.Pixels[at + c] * there);
        }
}
