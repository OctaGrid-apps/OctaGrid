using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Tests;

public sealed class ActionConfirmationTests
{
    [Fact]
    public void The_v1_fingerprint_of_an_action_does_not_change()
    {
        var profile = new PrinterProfile(
            Guid.Parse("00000000-0000-0000-0000-000000000001"), "acme.fake",
            new Dictionary<string, string> { ["host"] = "printer.local" });
        var action = new PrinterActionDescriptor(
            "purge", "Purge", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle, UniversalPrinterState.Completed])
        {
            Parameters =
            [
                new SettingField("length", "Length", SettingFieldType.Number) { Minimum = 1, Maximum = 100 },
                new SettingField("material", "Material", SettingFieldType.Choice, Choices: ["PLA", "PETG"]),
            ],
        };

        Assert.Equal("v1:FB5A3EFD8A583CAC0F36E78553A18675DFC6F1561428CB538D75F14EBEB8B289", ActionConfirmation.Fingerprint(profile, ["host"], "target", action, user: null));
    }
}
