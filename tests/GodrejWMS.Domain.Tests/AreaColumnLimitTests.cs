using GodrejWMS.Domain.Entities;

namespace GodrejWMS.Domain.Tests;

public class AreaColumnLimitTests
{
    [Fact]
    public void FloorArea_MayHaveMoreThan50Columns_ForExampleA52LineFloor()
        => Assert.True(LocationTypeIds.MaxColumnsPerArea(LocationTypeIds.Floor) >= 52);

    [Theory]
    [InlineData(LocationTypeIds.Rack)]
    [InlineData(LocationTypeIds.Pallet)]
    [InlineData(LocationTypeIds.Yard)]
    public void OtherTypes_KeepTheLimitOf50Columns(int typeId)
        => Assert.Equal(50, LocationTypeIds.MaxColumnsPerArea(typeId));
}
