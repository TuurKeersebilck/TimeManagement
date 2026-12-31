using TimeManagementBackend.Models.DTOs;

namespace TimeManagementBackend.Tests.Models;

public class SingleLineAttributeTests
{
    [Theory]
    [InlineData("Emma Employee")]
    [InlineData("Zoë D'Hondt-Özgür (Jr.)")]
    [InlineData("山田 太郎")]
    [InlineData("Emma \U0001F600")]
    public void AllowsNames(string name) => Assert.True(new SingleLineAttribute().IsValid(name));

    [Theory]
    [InlineData("Emma\rExtra;row")]
    [InlineData("Emma\nExtra;row")]
    [InlineData("Emma\n")]
    [InlineData("\tEmma")]
    [InlineData("Emma\u2028Extra")]
    [InlineData("Emma\0")]
    public void RefusesLineBreaksAndControlCharacters(string name) => Assert.False(new SingleLineAttribute().IsValid(name));
}
