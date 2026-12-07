using GodrejWMS.Application.Features.Productivity;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class UserNameMatchingTests
{
    [Theory]
    [InlineData("picker 6", "picker6@godrejwms")]
    [InlineData("picker6", "picker6@godrejwms")]
    [InlineData("Picker6@GodrejWMS", "picker6@godrejwms")]
    [InlineData("picker6@godrejwms", "picker6")]
    public void SimilarSpellings_AreTheSamePerson(string typed, string stored) => Assert.True(OrderTiming.Same(typed, stored));

    [Theory]
    [InlineData("picker1", "picker10@godrejwms")]
    [InlineData("picker6", "picker5@godrejwms")]
    [InlineData("", "picker6@godrejwms")]
    public void DifferentPeople_AreNotMerged(string typed, string stored) => Assert.False(OrderTiming.Same(typed, stored));
}
