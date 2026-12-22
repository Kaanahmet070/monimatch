using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

public sealed class CardReaderTests
{
    private const int PhotoWidth = 1600;
    private const int PhotoHeight = 1200;

    private static readonly (string, PatchFill)[] Fills =
    [
        ("white", PatchFill.Gray(255)),
        ("black", PatchFill.Gray(0)),
        ("lines 1:1", PatchFill.GrayLines(255, 1, 1)),
        ("lines 1:3", PatchFill.GrayLines(255, 1, 3)),
        ("gray 64", PatchFill.Gray(64)),
        ("gray 128", PatchFill.Gray(128)),
        ("gray 186", PatchFill.Gray(186)),
        ("red 200", new PatchFill(200, 0, 0)),
    ];

    private static PhotoCard Card(int id = 345) => PhotoCard.Create(1920, 1080, id, Fills);

    private static CardReading Read(PhotoImage image, PhotoCard card) => CardReader.Read(image, card, TestContext.Current.CancellationToken);

    /// <summary>What the synthetic camera should read for a patch: exposure × display light × lit share + stray light.</summary>
    private static double Expected(PatchFill fill, int channel, double exposure = 0.8) =>
        (exposure * SyntheticPhoto.Gamma22(channel switch { 0 => fill.R, 1 => fill.G, _ => fill.B }, channel) * fill.LitFraction) + 0.01;

    [Fact]
    public void The_card_draws_its_marks_identity_and_patches()
    {
        var card = Card();
        var pixels = card.Render();
        byte At(double x, double y) => pixels[(((int)y * card.Width) + (int)x) * 3];
        var m = card.Module;

        m.Should().Be(18);
        foreach (var (x, y) in card.MarkCenters)
        {
            (At(x, y), At(x + (1.5 * m), y), At(x + (2.5 * m), y), At(x + (4 * m), y)).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255));
        }

        At(card.OrientationSpots[0].X, card.OrientationSpots[0].Y).Should().Be(255);
        card.OrientationSpots.Skip(1).Select(s => At(s.X, s.Y)).Should().AllBeEquivalentTo((byte)0);
        var bits = card.IdentityCells.Select(c => At(c.X + m, c.Y + m) == 255).ToList();
        PhotoCard.IdentityFromBits(bits).Should().Be(345);

        var lines = card.Patches[2];
        (At(lines.X + 5, lines.Y), At(lines.X + 5, lines.Y + 1), At(lines.X + 5, lines.Y + 2)).Should().Be(((byte)255, (byte)0, (byte)255));
        var gray = card.Patches[5];
        At(gray.X + (gray.Width / 2), gray.Y + (gray.Height / 2)).Should().Be(128);
        card.Patches.Should().AllSatisfy(p => (p.X >= 12 * m && p.Y >= 12 * m && p.X + p.Width <= card.Width - (12 * m) && p.Y + p.Height <= card.Height - (10 * m)).Should().BeTrue());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(512)]
    [InlineData(1023)]
    public void Card_numbers_round_trip_and_a_flipped_cell_is_caught(int id)
    {
        var bits = PhotoCard.IdentityBits(id);
        PhotoCard.IdentityFromBits(bits).Should().Be(id);
        for (var i = 0; i < bits.Length; i++)
        {
            var flipped = (bool[])bits.Clone();
            flipped[i] = !flipped[i];
            PhotoCard.IdentityFromBits(flipped).Should().BeNull();
        }

        PhotoCard.IdentityFromBits(new bool[PhotoCard.IdCells]).Should().BeNull();
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(4, 0.08, 0)]
    [InlineData(90, 0, 1)]
    [InlineData(180, 0.05, 2)]
    [InlineData(267, 0.05, 3)]
    [InlineData(-8, 0.1, 0)]
    public void A_card_is_found_at_any_angle_and_its_patches_read(double degrees, double keystone, int turns)
    {
        var card = Card();
        var scale = Math.Abs(Math.Sin(degrees * Math.PI / 180)) > 0.5 ? 0.55 : 0.75;
        var photo = SyntheticPhoto.Take(card, SyntheticPhoto.Place(card, PhotoWidth, PhotoHeight, scale, degrees, keystone), PhotoWidth, PhotoHeight);

        var reading = Read(photo, card);

        reading.Problems.Should().BeEmpty();
        reading.Usable.Should().BeTrue();
        reading.Id.Should().Be(345);
        reading.QuarterTurns.Should().Be(turns);
        reading.ModulePixels.Should().BeApproximately(18 * scale, 18 * scale * 0.25);
        reading.Patches.Should().HaveCount(Fills.Length);
        foreach (var patch in reading.Patches.Where(p => !p.Fill.IsLines))
        {
            patch.Mean.R.Should().BeApproximately(Expected(patch.Fill, 0), 0.002, patch.Name);
            patch.Mean.G.Should().BeApproximately(Expected(patch.Fill, 1), 0.002, patch.Name);
            patch.Mean.B.Should().BeApproximately(Expected(patch.Fill, 2), 0.002, patch.Name);
            patch.Samples.Should().BeGreaterThan(400);
        }

        foreach (var patch in reading.Patches.Where(p => p.Fill.IsLines))
        {
            patch.Mean.G.Should().BeApproximately(Expected(patch.Fill, 1), 0.03 * Expected(patch.Fill, 1), patch.Name);
        }
    }

    [Fact]
    public void Noise_averages_out_and_is_reported_as_spread()
    {
        var card = Card();
        var photo = SyntheticPhoto.Take(card, SyntheticPhoto.Place(card, PhotoWidth, PhotoHeight, 0.75, 2), PhotoWidth, PhotoHeight, noise: 0.01, seed: 7);

        var reading = Read(photo, card);

        reading.Usable.Should().BeTrue();
        var gray = reading.Patches.Single(p => p.Name == "gray 128");
        gray.Mean.G.Should().BeApproximately(Expected(gray.Fill, 1), 0.002);
        gray.Median.G.Should().BeApproximately(Expected(gray.Fill, 1), 0.003);
        gray.Spread.G.Should().BeInRange(0.006, 0.011); // The trimmed set loses the tails of a 0.01 normal spread.
    }

    [Fact]
    public void A_processed_photo_is_found_and_read_back_as_light()
    {
        var card = Card();
        static double Srgb(double v) => v <= 0.0031308 ? 12.92 * v : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055;
        var photo = SyntheticPhoto.Take(card, SyntheticPhoto.Place(card, PhotoWidth, PhotoHeight, 0.7, 10, 0.05), PhotoWidth, PhotoHeight,
            camera: Srgb, encoding: PhotoEncoding.DisplayReferred);

        var reading = Read(photo, card);

        reading.Usable.Should().BeTrue();
        var gray = reading.Patches.Single(p => p.Name == "gray 128");
        gray.Mean.G.Should().BeApproximately(Expected(gray.Fill, 1), 0.002);
        var lines = reading.Patches.Single(p => p.Name == "lines 1:3");
        lines.Mean.G.Should().BeApproximately(Expected(lines.Fill, 1), 0.02 * Expected(lines.Fill, 1));
    }

    [Fact]
    public void Clipped_patches_are_named()
    {
        var card = Card();
        var photo = SyntheticPhoto.Take(card, SyntheticPhoto.Place(card, PhotoWidth, PhotoHeight, 0.75, 0), PhotoWidth, PhotoHeight, exposure: 1.5);

        var reading = Read(photo, card);

        reading.Found.Should().BeTrue();
        reading.Usable.Should().BeFalse();
        reading.Problems.Should().Contain("The patch 'white' is clipped (too bright for the exposure): lower the exposure.");
        reading.Patches.Single(p => p.Name == "white").ClippedFraction.Should().Be(1);
    }

    [Fact]
    public void Glare_across_a_patch_is_named()
    {
        // A reflection of a lamp: a bright spot over part of the card.
        var card = Card();
        var photo = SyntheticPhoto.Take(card, SyntheticPhoto.Place(card, PhotoWidth, PhotoHeight, 0.75, 0), PhotoWidth, PhotoHeight,
            glare: (x, y) => 0.08 * Math.Exp(-((Math.Pow(x - 870, 2) + Math.Pow(y - 640, 2)) / (2 * 50.0 * 50.0))));

        var reading = Read(photo, card);

        reading.Found.Should().BeTrue();
        reading.Problems.Should().Contain(p => p.Contains("brighter on one side", StringComparison.Ordinal));
        reading.Patches.Max(p => p.Spot).Should().BeGreaterThan(CardReader.MaxSpot);
    }

    [Fact]
    public void A_photo_of_another_card_is_named()
    {
        var shown = Card(12);
        var photo = SyntheticPhoto.Take(shown, SyntheticPhoto.Place(shown, PhotoWidth, PhotoHeight, 0.75, 0), PhotoWidth, PhotoHeight);

        var reading = Read(photo, Card(13));

        reading.Id.Should().Be(12);
        reading.Problems.Should().ContainSingle().Which.Should().Be("This is a photo of card 12, not of card 13.");
    }

    [Fact]
    public void A_card_cut_by_the_frame_is_not_used()
    {
        var card = Card();
        var corners = SyntheticPhoto.Place(card, PhotoWidth, PhotoHeight, 0.9, 0).Select(c => (c.X + 300, c.Y)).ToArray();
        var photo = SyntheticPhoto.Take(card, corners, PhotoWidth, PhotoHeight);

        var reading = Read(photo, card);

        reading.Found.Should().BeFalse();
        reading.Patches.Should().BeEmpty();
        reading.Problems.Should().ContainSingle().Which.Should().StartWith("Only 2 of the card's 4 corner marks were found");
    }

    [Fact]
    public void Pictures_without_a_card_are_refused_calmly()
    {
        var random = new Random(3);
        PhotoImage[] pictures =
        [
            SyntheticPhoto.Filled(800, 600, (_, _) => 0),
            SyntheticPhoto.Filled(800, 600, (_, _) => 1),
            SyntheticPhoto.Filled(800, 600, (x, y) => (float)random.NextDouble()),
            SyntheticPhoto.Filled(800, 600, (x, y) => ((x / 7) + (y / 7)) % 2),
            SyntheticPhoto.Filled(800, 600, (x, _) => (x / 3) % 2),
            SyntheticPhoto.Filled(16, 16, (_, _) => 0.5f),
        ];

        foreach (var picture in pictures)
        {
            var reading = Read(picture, Card());
            reading.Found.Should().BeFalse();
            reading.Problems.Should().ContainSingle();
        }
    }

    [Fact]
    public void A_card_too_many_patches_or_a_portrait_screen_is_refused()
    {
        var many = Enumerable.Range(0, 101).Select(i => (i.ToString(System.Globalization.CultureInfo.InvariantCulture), PatchFill.Gray(1))).ToList();

        ((Action)(() => PhotoCard.Create(1920, 1080, 1, many))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => PhotoCard.Create(1080, 1920, 1, Fills))).Should().Throw<ArgumentException>();
        ((Action)(() => PhotoCard.Create(1920, 1080, PhotoCard.MaxId + 1, Fills))).Should().Throw<ArgumentOutOfRangeException>();
    }
}
