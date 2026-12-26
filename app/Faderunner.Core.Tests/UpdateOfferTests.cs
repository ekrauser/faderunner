using Faderunner.Core.Loading;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

/// <summary>
/// What the control window's App page says of the board's firmware and the firmware the
/// app carries, and when it offers to load one onto the other.
/// </summary>
public class UpdateOfferTests
{
    private const int App = 2;

    private static CarriedFirmware Carries(string version, int protocol = App) =>
        CarriedFirmware.Of(FirmwareImage.Parse(LoaderClientTests.MakeImage(0x400, 5, version)), protocol);

    private static BoardSeen Running(string version, int protocol = App) => new(new BoardAnswer(protocol, version, 5));

    private static BoardSeen InLoader(string why, string image, string version, int protocol = 1) =>
        new(null, true, new LoaderInfo(protocol, "1.0", 0x08004000, 0x1B800, 256, why, image, version));

    private static UpdateOffer Offer(BoardSeen board, CarriedFirmware carried) => UpdateOffer.For(board, carried, App);

    // ---- A board the app is using -------------------------------------------------------

    [Fact]
    public void Newer_firmware_in_the_app_is_offered_as_an_update()
    {
        UpdateOffer offer = Offer(Running("0.3.1"), Carries("0.3.2"));

        Assert.Equal("0.3.1", offer.OnBoard);
        Assert.Equal("0.3.2", offer.InApp);
        Assert.Equal("This app carries newer firmware than the board has.", offer.Note);
        Assert.Equal("Update the board", offer.Button);
        Assert.True(offer.Recommended);
        Assert.False(offer.Alert);
        Assert.True(offer.CanLoad);
    }

    [Fact]
    public void The_same_firmware_is_not_offered()
    {
        UpdateOffer offer = Offer(Running("0.3.2"), Carries("0.3.2"));

        Assert.Null(offer.Button);
        Assert.Equal("The board has the firmware this app carries.", offer.Note);
        Assert.False(offer.Alert);
        Assert.True(offer.CanLoad);
    }

    [Fact]
    public void Older_firmware_in_the_app_is_offered_by_its_name_and_not_as_an_update()
    {
        UpdateOffer offer = Offer(Running("0.4.0"), Carries("0.3.2"));

        Assert.Equal("The board has newer firmware than this app carries.", offer.Note);
        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
        Assert.False(offer.Recommended);
    }

    [Theory]
    [InlineData("0.3.10", "0.3.9", true)]
    [InlineData("0.10.0", "0.9.9", true)]
    [InlineData("1.0", "0.9.9", true)]
    [InlineData("0.3.2", "0.3.10", false)]
    public void Versions_are_ordered_by_their_numbers_and_not_as_text(string carried, string board, bool update)
    {
        Assert.Equal(update, Offer(Running(board), Carries(carried)).Recommended);
    }

    [Fact]
    public void Firmware_whose_name_is_not_numbers_is_offered_without_saying_which_is_newer()
    {
        UpdateOffer offer = Offer(Running("bring-up 3"), Carries("0.3.2"));

        Assert.Equal("The two differ, and what they are called does not say which is newer.", offer.Note);
        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
        Assert.False(offer.Recommended);
    }

    [Fact]
    public void An_app_built_without_firmware_says_so_and_takes_a_file()
    {
        UpdateOffer offer = Offer(Running("0.3.2"), CarriedFirmware.None);

        Assert.Equal("None", offer.InApp);
        Assert.StartsWith("This app was built without firmware.", offer.Note);
        Assert.Null(offer.Button);
        Assert.True(offer.CanLoad);
        Assert.False(offer.Alert);
    }

    [Fact]
    public void A_damaged_image_in_the_app_is_named_and_never_offered()
    {
        byte[] damaged = LoaderClientTests.MakeImage(0x400, 5, "0.3.2");
        damaged[0x300] ^= 0x40;
        CarriedFirmware carried = CarriedFirmware.Read(damaged, "2");

        UpdateOffer offer = Offer(Running("0.3.1"), carried);

        Assert.Equal("None that can be used", offer.InApp);
        Assert.StartsWith("The firmware built into this app cannot be used:", offer.Note);
        Assert.Null(offer.Button);
        Assert.True(offer.Alert);
        Assert.True(offer.CanLoad);
    }

    [Fact]
    public void Carried_firmware_that_speaks_another_protocol_than_the_app_is_not_offered()
    {
        UpdateOffer offer = Offer(Running("0.3.1"), Carries("0.3.2", protocol: 1));

        Assert.Equal("0.3.2, speaking protocol 1", offer.InApp);
        Assert.Null(offer.Button);
        Assert.True(offer.Alert);
        Assert.Contains("does not speak protocol 2", offer.Note);
        Assert.Contains("build the firmware and the app again from one source", offer.Note);
    }

    [Fact]
    public void Carried_firmware_whose_protocol_the_build_did_not_name_is_not_offered()
    {
        CarriedFirmware carried = CarriedFirmware.Read(LoaderClientTests.MakeImage(0x400, 5, "0.3.2"), null);

        UpdateOffer offer = Offer(Running("0.3.1"), carried);

        Assert.Null(offer.Button);
        Assert.Equal("0.3.2, speaking a protocol the build did not name", offer.InApp);
    }

    // ---- A board that speaks another protocol -------------------------------------------

    [Fact]
    public void A_board_that_speaks_another_protocol_is_named_and_the_update_offered()
    {
        UpdateOffer offer = Offer(Running("0.3.2", protocol: 1), Carries("0.4.0"));

        Assert.Equal("0.3.2, speaking protocol 1", offer.OnBoard);
        Assert.Equal(
            "The board speaks protocol 1 and this app speaks 2, so the app cannot use it. This app carries 0.4.0, which speaks protocol 2.",
            offer.Note);
        Assert.True(offer.Alert);
        Assert.Equal("Update the board", offer.Button);
        Assert.True(offer.Recommended);
    }

    [Fact]
    public void A_board_on_firmware_0_3_2_is_offered_the_0_4_0_that_this_app_carries()
    {
        // The case there is: firmware 0.3.2 speaks protocol 2, and this app speaks 3 and
        // carries 0.4.0, which speaks 3 as well. With the app's own number, not the one
        // these tests make up.
        Assert.Equal(3, ProtocolConstants.Version);

        UpdateOffer offer = UpdateOffer.For(Running("0.3.2", protocol: 2), Carries("0.4.0", protocol: ProtocolConstants.Version));

        Assert.Equal("0.3.2, speaking protocol 2", offer.OnBoard);
        Assert.Equal("0.4.0", offer.InApp);
        Assert.Equal(
            "The board speaks protocol 2 and this app speaks 3, so the app cannot use it. This app carries 0.4.0, which speaks protocol 3.",
            offer.Note);
        Assert.True(offer.Alert);
        Assert.Equal("Update the board", offer.Button);
        Assert.True(offer.Recommended);
        Assert.True(offer.CanLoad);
    }

    [Fact]
    public void A_board_that_speaks_another_protocol_is_not_offered_firmware_that_does_not_speak_the_apps()
    {
        UpdateOffer offer = Offer(Running("0.3.2", protocol: 1), Carries("0.3.2", protocol: 1));

        Assert.Null(offer.Button);
        Assert.True(offer.Alert);
        Assert.StartsWith("The board speaks protocol 1 and this app speaks 2, so the app cannot use it.", offer.Note);
        Assert.Contains("it is not offered", offer.Note);
        Assert.True(offer.CanLoad);
    }

    [Fact]
    public void A_board_that_speaks_another_protocol_with_no_firmware_in_the_app_takes_a_file()
    {
        UpdateOffer offer = Offer(Running("0.3.2", protocol: 3), CarriedFirmware.None);

        Assert.Null(offer.Button);
        Assert.True(offer.CanLoad);
        Assert.Contains("This app was built without firmware.", offer.Note);
        Assert.Contains("an app that speaks protocol 3", offer.Note);
    }

    [Fact]
    public void A_board_ahead_of_the_app_in_protocol_and_firmware_is_not_pushed_back_as_an_update()
    {
        UpdateOffer offer = Offer(Running("0.5.0", protocol: 3), Carries("0.3.2"));

        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
        Assert.False(offer.Recommended);
        Assert.Contains("a newer app would use the board as it is", offer.Note);
    }

    // ---- A board that cannot be loaded from here ----------------------------------------

    [Fact]
    public void Firmware_from_before_the_loader_is_never_offered_a_load()
    {
        UpdateOffer offer = Offer(Running("0.1.0"), Carries("0.3.2"));

        Assert.Null(offer.Button);
        Assert.False(offer.CanLoad);
        Assert.Contains("from before the loader", offer.Note);
        Assert.Contains("make -C firmware/stm32 recover HUB=1", offer.Note);
    }

    [Fact]
    public void With_no_board_nothing_is_offered()
    {
        UpdateOffer offer = Offer(BoardSeen.Nothing, Carries("0.3.2"));

        Assert.Equal("No board to ask", offer.OnBoard);
        Assert.Equal("0.3.2", offer.InApp);
        Assert.Null(offer.Button);
        Assert.False(offer.CanLoad);
        Assert.False(offer.Alert);
    }

    // ---- A board in its loader ----------------------------------------------------------

    [Fact]
    public void A_board_in_its_loader_after_a_cut_load_is_offered_the_load()
    {
        UpdateOffer offer = Offer(InLoader("NOFW", "CRC", "0.3.2"), Carries("0.3.2"));

        Assert.Equal("0.3.2, not whole", offer.OnBoard);
        Assert.Equal(
            "The board is in its loader: the firmware in its flash is not whole, which is what a load that was cut off leaves. Its motors and button lights are off.",
            offer.Note);
        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
        Assert.True(offer.Recommended);
        Assert.True(offer.Alert);
    }

    [Fact]
    public void A_board_with_nothing_after_its_loader_is_offered_the_load()
    {
        UpdateOffer offer = Offer(InLoader("NOFW", "NONE", string.Empty), Carries("0.3.2"));

        Assert.Equal("None", offer.OnBoard);
        Assert.Contains("there is no firmware in its flash", offer.Note);
        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
    }

    [Fact]
    public void A_board_whose_watchdog_ended_three_starts_is_offered_other_firmware()
    {
        UpdateOffer offer = Offer(InLoader("HUNG", "OK", "0.3.1"), Carries("0.3.2"));

        Assert.Equal("0.3.1, not running", offer.OnBoard);
        Assert.StartsWith("The board is in its loader: its watchdog ended three starts of firmware 0.3.1 in a row.", offer.Note);
        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
        Assert.True(offer.Recommended);
    }

    [Fact]
    public void A_board_that_hung_on_the_firmware_the_app_carries_is_told_so()
    {
        UpdateOffer offer = Offer(InLoader("HUNG", "OK", "0.3.2"), Carries("0.3.2"));

        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
        Assert.False(offer.Recommended);
        Assert.EndsWith("loading it again is unlikely to help.", offer.Note);
    }

    [Fact]
    public void A_board_asked_into_its_loader_with_whole_firmware_says_how_to_start_it()
    {
        UpdateOffer offer = Offer(InLoader("ASKED", "OK", "0.3.1"), Carries("0.3.2"));

        Assert.Contains("because it was asked for", offer.Note);
        Assert.Contains("starts when the board is unplugged and plugged in again", offer.Note);
        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
    }

    [Fact]
    public void A_board_in_its_loader_with_no_firmware_in_the_app_takes_a_file()
    {
        UpdateOffer offer = Offer(InLoader("NOFW", "CRC", "0.3.2"), CarriedFirmware.None);

        Assert.Null(offer.Button);
        Assert.True(offer.CanLoad);
        Assert.Contains("This app was built without firmware.", offer.Note);
    }

    [Fact]
    public void A_loader_that_has_not_answered_yet_offers_nothing()
    {
        UpdateOffer offer = Offer(new BoardSeen(null, InLoader: true), Carries("0.3.2"));

        Assert.Equal("Not known", offer.OnBoard);
        Assert.Null(offer.Button);
        Assert.False(offer.CanLoad);
        Assert.False(offer.Alert);
    }

    [Fact]
    public void A_loader_that_could_not_be_asked_says_why_and_still_takes_a_load()
    {
        UpdateOffer offer = Offer(
            new BoardSeen(null, InLoader: true, LoaderProblem: "its port could not be opened (Access denied)"), Carries("0.3.2"));

        Assert.Contains("could not be asked what it holds: its port could not be opened (Access denied).", offer.Note);
        Assert.Contains("Another program may be loading it.", offer.Note);
        Assert.Equal("Load 0.3.2 onto the board", offer.Button);
        Assert.False(offer.Recommended);
        Assert.True(offer.Alert);
    }

    [Fact]
    public void A_loader_that_speaks_another_version_of_its_own_protocol_is_not_loaded_through()
    {
        UpdateOffer offer = Offer(InLoader("NOFW", "NONE", string.Empty, protocol: 2), Carries("0.3.2"));

        Assert.Null(offer.Button);
        Assert.False(offer.CanLoad);
        Assert.Contains("speaks version 2 of the loader's protocol", offer.Note);
    }

    // ---- What a build carries -----------------------------------------------------------

    [Fact]
    public void A_build_with_no_image_carries_none()
    {
        CarriedFirmware carried = CarriedFirmware.Read(null, "2");

        Assert.Null(carried.Image);
        Assert.Null(carried.Problem);
        Assert.Equal("This build carries no firmware.", carried.Describe());
    }

    [Fact]
    public void A_build_with_an_image_carries_it_with_the_protocol_the_build_named()
    {
        byte[] file = LoaderClientTests.MakeImage(0x400, 5, "0.3.2");

        CarriedFirmware carried = CarriedFirmware.Read(file, "2");

        Assert.Equal("0.3.2", carried.Image!.Version);
        Assert.Equal(2, carried.Protocol);
        Assert.Null(carried.Problem);
        Assert.Equal(
            $"This build carries firmware 0.3.2, 1024 bytes, CRC-32 {carried.Image.Checksum:X8}, speaking protocol 2.",
            carried.Describe());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("two")]
    [InlineData("-1")]
    public void A_protocol_the_build_did_not_name_is_unknown_and_not_guessed(string? named)
    {
        CarriedFirmware carried = CarriedFirmware.Read(LoaderClientTests.MakeImage(0x400, 5), named);

        Assert.NotNull(carried.Image);
        Assert.Equal(0, carried.Protocol);
    }

    [Fact]
    public void A_file_that_is_not_firmware_is_not_carried_whatever_the_build_put_in()
    {
        CarriedFirmware carried = CarriedFirmware.Read(new byte[2048], "2");

        Assert.Null(carried.Image);
        Assert.StartsWith("The firmware built into this app cannot be used: it has no faderunner header", carried.Problem);
        Assert.Equal(carried.Problem, carried.Describe());
    }

    // ---- Versions -----------------------------------------------------------------------

    [Theory]
    [InlineData("0.3.2", "0.3.2", 0)]
    [InlineData("0.3.2", "0.3.1", 1)]
    [InlineData("0.3.1", "0.3.2", -1)]
    [InlineData("0.3", "0.3.0", 0)]
    [InlineData("0.3.0.1", "0.3", 1)]
    [InlineData("0.10.0", "0.9.0", 1)]
    [InlineData("2", "10", -1)]
    public void Versions_compare_number_by_number(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(FirmwareVersion.Compare(a, b)!.Value));
    }

    [Theory]
    [InlineData("mock", "0.3.2")]
    [InlineData("0.3.2", "bring-up 3")]
    [InlineData("0.3.2-rc1", "0.3.2")]
    [InlineData("", "0.3.2")]
    [InlineData("0..2", "0.3.2")]
    [InlineData("0.3.2", "0.3.99999999999")]
    public void Names_that_are_not_numbers_and_dots_have_no_order(string a, string b)
    {
        Assert.Null(FirmwareVersion.Compare(a, b));
    }

    [Theory]
    [InlineData("0.1.0", true)]
    [InlineData("0.1.9", true)]
    [InlineData("0.2.0", false)]
    [InlineData("0.3.2", false)]
    [InlineData("bring-up 3", false)]
    public void Only_firmware_known_to_be_older_than_the_loader_counts_as_before_it(string version, bool before)
    {
        Assert.Equal(before, FirmwareVersion.IsBeforeTheLoader(version));
    }
}
