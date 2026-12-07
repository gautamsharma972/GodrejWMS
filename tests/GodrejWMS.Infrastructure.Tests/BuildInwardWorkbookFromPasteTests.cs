using GodrejWMS.Infrastructure.Services;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>Rows pasted from Excel become a workbook the normal inward reader understands, so a paste is checked exactly like an uploaded file.</summary>
public class BuildInwardWorkbookFromPasteTests
{
    private readonly ClosedXmlExcelService _service = new();

    private InwardSheet Read(string paste)
    {
        var (file, rows) = _service.BuildInwardWorkbookFromPaste(paste);
        using var stream = new MemoryStream(file);
        var sheet = Assert.Single(_service.ReadInwardWorkbook(stream));
        return new InwardSheet(sheet, rows);
    }

    private sealed record InwardSheet(GodrejWMS.Application.Features.Inward.Dtos.InwardSheetUploadData Data, int PastedRows);

    [Fact]
    public void WithHeaderRow_ColumnsAreFoundByLabel_EvenInADifferentOrder()
    {
        var s = Read("Pkd/Batch\tCode\tDescription\tQty\nJUN|2026\t40059327\tAgarbatti\t1,200\nJUL|2026\t40063613\tCombi\t40");

        Assert.True(s.Data.IsOrderSheet);
        Assert.Equal(2, s.PastedRows);
        Assert.Equal([40059327L, 40063613L], s.Data.Rows.Select(r => r.MaterialCode));
        Assert.Equal([1200m, 40m], s.Data.Rows.Select(r => r.QuantityBoxes));
        Assert.Empty(s.Data.RowsMissingPkm);
    }

    [Fact]
    public void WithoutHeaderRow_TheFirstRowIsNotLost_AndColumnsAreCodeDescriptionQtyPkm()
    {
        var s = Read("40059327\tAgarbatti\t50\tJUN|2026\r\n40063613\tCombi\t10\tJUL|2026\r\n");

        Assert.Equal(2, s.Data.Rows.Count);
        Assert.Equal(40059327L, s.Data.Rows[0].MaterialCode);
        Assert.Equal(50m, s.Data.Rows[0].QuantityBoxes);
        Assert.Equal("Agarbatti", s.Data.Rows[0].Description);
    }

    [Fact]
    public void ARowWithoutPkm_IsReportedMissing_SoTheWholeSheetIsFlaggedNotSilentlyAccepted()
    {
        var s = Read("Code\tDescription\tQty\tPkd/Batch\n40059327\tA\t5\tJUN|2026\n40063613\tB\t7\t");

        Assert.Equal([10], s.Data.RowsMissingPkm); // workbook row 10 = the 2nd pasted data row (data starts at row 9)
    }

    [Fact]
    public void ABadCodeWithQuantity_IsKeptAsAnUnreadableRow_NotDropped()
    {
        var s = Read("Code\tDescription\tQty\tPkd/Batch\nABC123\tTypo\t5\tJUN|2026\n40059327\tA\t5\tJUN|2026");

        Assert.Single(s.Data.Rows);
        Assert.Single(s.Data.UnreadableRows!);
    }

    [Fact]
    public void NothingPasted_IsRefusedWithAClearMessage()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => _service.BuildInwardWorkbookFromPaste("   \n\t\n"));
        Assert.Contains("Nothing was pasted", ex.Message);
    }
}
