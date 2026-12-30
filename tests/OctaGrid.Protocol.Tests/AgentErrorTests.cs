using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;

namespace OctaGrid.Protocol.Tests;

/// <summary>An error raised on the agent has to reach the caller as the same kind of error.</summary>
public sealed class AgentErrorTests
{
    [Fact]
    public void A_validation_error_comes_back_as_a_validation_exception_with_its_fields()
    {
        var original = new ValidationException(new Dictionary<string, string> { ["command"] = "Unknown command.", ["name"] = "Required." });

        var back = Assert.IsType<ValidationException>(AgentError.From(original).ToException());

        Assert.Equal(original.Errors, back.Errors);
        Assert.Equal(original.Message, back.Message);
    }

    [Fact]
    public void A_validation_error_of_one_field_keeps_its_message()
    {
        // The message is what the user is shown, as when the printer refuses a print and says why.
        var original = new ValidationException("printer", "The printer refused to start the print.");

        var back = Assert.IsType<ValidationException>(AgentError.From(original).ToException());

        Assert.Equal("The printer refused to start the print.", back.Message);
        Assert.Equal(original.Errors, back.Errors);
    }

    private static AppException KnownError(string type) => type switch
    {
        nameof(NotFoundException) => new NotFoundException("Printer", Guid.Empty),
        nameof(AuthenticationException) => new AuthenticationException("No user is signed in."),
        nameof(ForbiddenException) => new ForbiddenException("This action needs permission to send commands to the printer."),
        nameof(ActionUnavailableException) => new ActionUnavailableException("Light cannot run while the printer is Printing."),
        nameof(ActionChangedException) => new ActionChangedException("The action changed. Review it again."),
        nameof(StorageUnavailableException) => new StorageUnavailableException("This printer has no SD card."),
        nameof(CameraUnavailableException) => new CameraUnavailableException("The camera did not answer in time."),
        nameof(UnconfirmedCommandException) => new UnconfirmedCommandException("The printer did not answer."),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    [Theory]
    [InlineData(nameof(NotFoundException))]
    [InlineData(nameof(AuthenticationException))]
    [InlineData(nameof(ForbiddenException))]
    [InlineData(nameof(ActionUnavailableException))]
    [InlineData(nameof(ActionChangedException))]
    [InlineData(nameof(StorageUnavailableException))]
    [InlineData(nameof(CameraUnavailableException))]
    [InlineData(nameof(UnconfirmedCommandException))]
    public void A_known_kind_of_error_comes_back_as_its_own_type_with_its_message(string type)
    {
        var original = KnownError(type);
        var back = AgentError.From(original).ToException();

        Assert.IsType(original.GetType(), back);
        Assert.Equal(original.Message, back.Message);
    }

    [Fact]
    public void A_kind_of_error_this_side_does_not_know_keeps_what_the_agent_reported()
    {
        var error = new AgentError("/errors/printer-busy", "Printer Busy", "The printer is busy.");

        var back = Assert.IsType<AgentRequestException>(error.ToException());

        Assert.Equal("/errors/printer-busy", back.TypeUri);
        Assert.Equal("Printer Busy", back.Title);
        Assert.Equal("The printer is busy.", back.Message);
        Assert.Same(error, back.Error);
    }

    [Fact]
    public void An_error_survives_another_trip()
    {
        var error = new AgentError("/errors/printer-busy", "Printer Busy", "The printer is busy.");

        Assert.Equal(error, AgentError.From(error.ToException()));
    }
}
