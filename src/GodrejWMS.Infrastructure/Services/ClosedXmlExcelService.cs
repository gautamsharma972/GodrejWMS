using ClosedXML.Excel;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Dtos;
using GodrejWMS.Application.Features.Inward;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Application.Features.InventoryMovement.Dtos;
using GodrejWMS.Application.Features.Locations.Dtos;
using GodrejWMS.Application.Features.Materials.Dtos;
using GodrejWMS.Application.Features.Pullout.Dtos;
using GodrejWMS.Application.Features.Reports.Dtos;
using GodrejWMS.Application.Features.Racks.Dtos;
using GodrejWMS.Application.Features.Reports.Core;
using GodrejWMS.Application.Features.StockMaster.Dtos;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>
/// Reads/writes the exact spreadsheet layouts captured in the source "logic_rackproject.xlsx"
/// workbook. Column order follows the reference sheets 1:1 (MaterialMaster / inward /
/// "Format inventory pullout-upload" / "Format inventory master" / "Format invent pullout-download");
/// each reader locates its header row by scanning for a recognizable first-column label so a
/// stray title row above the header (as in the "inward" sheet) doesn't break parsing.
/// </summary>
public class ClosedXmlExcelService : IExcelService
{
    public byte[] WriteLowStockLocations(IReadOnlyList<LowStockLocationDto> rows, IReadOnlyList<MovementReasonDto> reasons)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Low Stock Locations");
        string[] headers = ["Material Code", "Material Description", "PKM", "Source Location", "Box Qty", "MRP", "Destination Location", "Move Quantity", "Reason Code"];
        WriteHeader(ws, headers);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = i + 2;
            var item = rows[i];
            ws.Cell(row, 1).Value = item.MaterialNumber.ToString();
            ws.Cell(row, 1).Style.NumberFormat.Format = "@";
            ws.Cell(row, 2).Value = item.MaterialDescription;
            ws.Cell(row, 3).Value = item.MfgMonthLabel;
            ws.Cell(row, 4).Value = item.LocationCode;
            ws.Cell(row, 5).Value = item.QuantityBoxes;
            ws.Cell(row, 6).Value = item.MrpPrice;
            ws.Cell(row, 5).Style.NumberFormat.Format = "0.###";
            ws.Cell(row, 6).Style.NumberFormat.Format = "#,##0.00";
        }
        ws.SheetView.FreezeRows(1);
        ws.RangeUsed()?.SetAutoFilter();
        ws.Columns(1, 9).AdjustToContents(10, 45);
        double[] minimumWidths = [18, 34, 14, 18, 12, 12, 22, 16, 22];
        for (var column = 1; column <= minimumWidths.Length; column++)
            ws.Column(column).Width = Math.Max(ws.Column(column).Width, minimumWidths[column - 1]);
        ws.Range(2, 7, Math.Max(2, rows.Count + 1), 9).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF7D6");

        var reasonsSheet = workbook.Worksheets.Add("Movement Reasons");
        WriteHeader(reasonsSheet, ["Reason Code", "Description"]);
        var activeReasons = reasons.Where(reason => reason.IsActive).OrderBy(reason => reason.DisplayName).ToList();
        for (var i = 0; i < activeReasons.Count; i++)
        {
            reasonsSheet.Cell(i + 2, 1).Value = activeReasons[i].Code;
            reasonsSheet.Cell(i + 2, 2).Value = activeReasons[i].DisplayName;
        }
        if (activeReasons.Count > 0 && rows.Count > 0)
        {
            reasonsSheet.Range(2, 1, activeReasons.Count + 1, 1)
                .AddToNamed("LowStockMovementReasonCodes", XLScope.Workbook);
            var reasonValidation = ws.Range(2, 9, rows.Count + 1, 9).CreateDataValidation();
            reasonValidation.List("LowStockMovementReasonCodes");
            reasonValidation.IgnoreBlanks = true;
            reasonValidation.InCellDropdown = true;
            reasonValidation.ShowErrorMessage = true;
            reasonValidation.ErrorTitle = "Invalid reason code";
            reasonValidation.ErrorMessage = "Select an active reason code from the dropdown.";
        }
        reasonsSheet.SheetView.FreezeRows(1);
        reasonsSheet.RangeUsed()?.SetAutoFilter();
        reasonsSheet.Columns(1, 2).AdjustToContents(12, 45);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public IReadOnlyList<LowStockMovementImportRow> ReadLowStockMovements(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();
        var headerRow = FindHeaderRow(ws, "Material Code");
        var rows = new List<LowStockMovementImportRow>();
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? headerRow;
        for (var row = headerRow + 1; row <= lastRow; row++)
        {
            if (ws.Cell(row, 1).IsEmpty() && ws.Cell(row, 7).IsEmpty()) continue;
            if (!ws.Cell(row, 1).TryGetValue(out long materialNumber) || materialNumber <= 0)
                throw new InvalidOperationException($"Row {row}: Material Code is required.");
            var destination = ws.Cell(row, 7).GetString().Trim();
            if (destination.Length == 0) continue;
            var quantity = ReadDecimal(ws.Cell(row, 8));
            if (quantity <= 0) throw new InvalidOperationException($"Row {row}: Move Quantity must be greater than zero.");
            var reason = ws.Cell(row, 9).GetString().Trim();
            if (reason.Length == 0) throw new InvalidOperationException($"Row {row}: Reason Code is required.");
            rows.Add(new LowStockMovementImportRow(
                materialNumber,
                ws.Cell(row, 3).GetString().Trim(),
                ws.Cell(row, 4).GetString().Trim(),
                destination,
                quantity,
                reason,
                row));
        }
        if (rows.Count == 0) throw new InvalidOperationException("No movement rows were found. Enter Destination Location, Move Quantity, and Reason Code.");
        return rows;
    }

    public byte[] WriteOperationalReport(string title,
        IReadOnlyList<(string Header, Func<ReportRow, string> Value)> columns,
        IReadOnlyList<ReportRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(title.Length > 31 ? title[..31] : title);
        for (var column = 0; column < columns.Count; column++)
        {
            var cell = sheet.Cell(1, column + 1);
            cell.Value = columns[column].Header;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EAF2FF");
        }
        for (var row = 0; row < rows.Count; row++)
            for (var column = 0; column < columns.Count; column++)
                sheet.Cell(row + 2, column + 1).Value = columns[column].Value(rows[row]);
        sheet.SheetView.FreezeRows(1);
        sheet.RangeUsed()?.SetAutoFilter();
        sheet.Columns().AdjustToContents(8, 45);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
    public byte[] WriteSheets(IReadOnlyList<ExcelSheet> sheets)
    {
        using var workbook = new XLWorkbook();
        foreach (var data in sheets)
        {
            var sheet = workbook.Worksheets.Add(data.Name.Length > 31 ? data.Name[..31] : data.Name);
            for (var column = 0; column < data.Headers.Count; column++)
            {
                var cell = sheet.Cell(1, column + 1);
                cell.Value = data.Headers[column];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EAF2FF");
            }

            for (var row = 0; row < data.Rows.Count; row++)
            {
                for (var column = 0; column < data.Headers.Count && column < data.Rows[row].Count; column++)
                {
                    var cell = sheet.Cell(row + 2, column + 1);
                    switch (data.Rows[row][column])
                    {
                        case null: break;
                        case int number: cell.Value = number; break;
                        case long number: cell.Value = number; break;
                        case decimal number: cell.Value = number; break;
                        case double number: cell.Value = number; break;
                        case var other: cell.Value = other.ToString(); break;
                    }
                }
            }

            sheet.SheetView.FreezeRows(1);
            sheet.RangeUsed()?.SetAutoFilter();
            sheet.Columns().AdjustToContents(8, 55);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteTable(string title, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(title.Length > 31 ? title[..31] : title);
        for (var column = 0; column < headers.Count; column++)
        {
            var cell = sheet.Cell(1, column + 1);
            cell.Value = headers[column];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EAF2FF");
        }

        for (var row = 0; row < rows.Count; row++)
            for (var column = 0; column < headers.Count && column < rows[row].Count; column++)
                sheet.Cell(row + 2, column + 1).Value = rows[row][column];
        sheet.SheetView.FreezeRows(1);
        sheet.RangeUsed()?.SetAutoFilter();
        sheet.Columns().AdjustToContents(8, 45);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public IReadOnlyList<MaterialImportRow> ReadMaterialMaster(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();

        var headerRow = FindHeaderRow(ws, "Material Number");
        var rows = new List<MaterialImportRow>();

        // Optional storage columns, found by header so older 18-column files still import (they leave the overrides alone).
        var lastHeader = ws.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 0;
        int? ColumnOf(string header) => Enumerable.Range(1, lastHeader)
            .Where(c => ws.Cell(headerRow, c).GetString().Trim().Equals(header, StringComparison.OrdinalIgnoreCase))
            .Select(c => (int?)c).FirstOrDefault();
        var storageRuleColumn = ColumnOf("Storage Rule");
        var highestLevelColumn = ColumnOf("Highest Rack Level");
        var floorSizeColumn = ColumnOf("Floor Pallet Size");
        string? Optional(int? column, int row) => column is { } c ? ws.Cell(row, c).GetFormattedString().Trim() : null;

        var row = headerRow + 1;
        while (true)
        {
            var cellA = ws.Cell(row, 1);
            if (cellA.IsEmpty() || !cellA.TryGetValue(out long materialNumber) || materialNumber <= 0)
            {
                break;
            }

            var seasonCode = ParseSeasonCode(ws.Cell(row, 17).GetString());
            var movementTypeCode = ParseMovementTypeCode(ws.Cell(row, 18).GetString());

            rows.Add(new MaterialImportRow(
                MaterialNumber: materialNumber,
                Description: ws.Cell(row, 2).GetString().Trim(),
                BrandCode: ws.Cell(row, 3).GetString().Trim(),
                AopCode: ws.Cell(row, 4).GetString().Trim(),
                DesignType: ws.Cell(row, 5).GetString().Trim(),
                CharacteristicValue: NullIfEmpty(ws.Cell(row, 8).GetString()),
                PackSize: (int)ReadDecimal(ws.Cell(row, 6)),
                MrpPrice: ReadDecimal(ws.Cell(row, 7)),
                LengthMm: ReadDecimal(ws.Cell(row, 9)),
                WidthMm: ReadDecimal(ws.Cell(row, 10)),
                HeightMm: ReadDecimal(ws.Cell(row, 11)),
                NetWeightKg: ReadDecimal(ws.Cell(row, 13)),
                GrossWeightKg: ReadDecimal(ws.Cell(row, 14)),
                PalletCapacityBoxes: (int)ReadDecimal(ws.Cell(row, 15)),
                MovementTypeCode: movementTypeCode,
                SeasonCode: seasonCode,
                RowNumber: row,
                StorageRuleText: Optional(storageRuleColumn, row),
                HighestRackLevelText: Optional(highestLevelColumn, row),
                FloorPalletSizeText: Optional(floorSizeColumn, row)));

            row++;
        }

        return rows;
    }

    // Headers of the SAP-style material upload ("Hight" is spelled as in the source file). Matched by name, in any order.
    private static readonly string[] SapMaterialHeaders =
    [
        "Material Number", "Material Description", "MRP Price", "Each", "Characteristic Value", "Net Weight", "Gross Weight",
        "Length", "Width", "Hight", "Volume", "Mother Brand/Level 2", "AOP Track Code Description", "Stack Norm"
    ];

    // Any of these marks a sheet as the SAP-style layout; the older MaterialMaster layout has none of them.
    private static readonly string[] SapOnlyMaterialHeaders = ["Mother Brand/Level 2", "AOP Track Code Description", "Stack Norm"];

    public IReadOnlyList<SapMaterialRow>? TryReadSapMaterialMaster(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();

        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var headerRow = 0;
        for (var r = 1; r <= 10 && headerRow == 0; r++)
        {
            columns.Clear();
            foreach (var cell in ws.Row(r).CellsUsed())
            {
                var name = string.Join(' ', cell.GetFormattedString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                columns.TryAdd(name, cell.Address.ColumnNumber);
            }

            if (SapOnlyMaterialHeaders.Any(columns.ContainsKey)) headerRow = r;
        }

        if (headerRow == 0) return null;

        // Volume is not read: it is always worked out from the three dimensions.
        var missing = SapMaterialHeaders.Where(h => h != "Volume" && !columns.ContainsKey(h)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"The sheet is missing these columns: {string.Join(", ", missing)}.");
        }

        IXLCell Cell(IXLRow row, string header) => row.Cell(columns[header]);
        string Text(IXLRow row, string header)
        {
            var cell = Cell(row, header);
            return cell.Value.IsError ? string.Empty : cell.GetFormattedString().Trim().ToUpperInvariant();
        }

        decimal Number(IXLRow row, string header)
        {
            var value = Cell(row, header).Value;
            decimal n;
            if (value.IsNumber) n = (decimal)value.GetNumber();
            else if (!decimal.TryParse(Text(row, header), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out n)) n = 0m;
            return Math.Round(Math.Clamp(n, 0m, 10_000_000m), 4);
        }

        int Whole(IXLRow row, string header) => (int)Math.Min(Number(row, header), 1_000_000m);

        var rows = new List<SapMaterialRow>();
        foreach (var row in ws.RowsUsed().Where(x => x.RowNumber() > headerRow))
        {
            var numberValue = Cell(row, "Material Number").Value;
            var numberText = numberValue.IsNumber
                ? ((decimal)numberValue.GetNumber()).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                : Text(row, "Material Number");
            var description = Text(row, "Material Description");
            if (numberText.Length == 0 && description.Length == 0) continue;

            // The material code is the last 8 characters of the 18-character material number.
            var code = numberText.Length > 8 ? numberText[^8..] : numberText;
            rows.Add(new SapMaterialRow(
                RowNumber: row.RowNumber(),
                MaterialNumberText: numberText,
                MaterialNumber: long.TryParse(code, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0,
                Description: description,
                MrpPrice: Number(row, "MRP Price"),
                PackSize: Whole(row, "Each"),
                CharacteristicValue: Text(row, "Characteristic Value"),
                NetWeightKg: Number(row, "Net Weight"),
                GrossWeightKg: Number(row, "Gross Weight"),
                LengthMm: Number(row, "Length") * 10,   // the sheet is in cm
                WidthMm: Number(row, "Width") * 10,
                HeightMm: Number(row, "Hight") * 10,
                BrandCode: Text(row, "Mother Brand/Level 2"),
                AopText: Text(row, "AOP Track Code Description"),
                StackNorm: Whole(row, "Stack Norm")));
        }

        return rows;
    }

    public byte[] WriteSapMaterialTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("MaterialMaster");
        for (var c = 0; c < SapMaterialHeaders.Length; c++)
        {
            ws.Cell(1, c + 1).Value = SapMaterialHeaders[c];
            ws.Cell(1, c + 1).Style.Font.Bold = true;
        }

        object[] sample =
        [
            "000000000040019311", "GK ADV FAST CARD PO10 P480 M10 CSD", 10, 480, "GGAF1", 0.08, 0.152,
            40, 20, 22.4, 17920, "GK", "FAST CARD", 6
        ];
        ws.Column(1).Style.NumberFormat.Format = "@";
        for (var c = 0; c < sample.Length; c++) ws.Cell(2, c + 1).Value = XLCellValue.FromObject(sample[c]);
        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteMaterialMasterTemplate()
    {
        string[] headers =
        [
            "Material Number",
            "Material Description",
            "Brand Code",
            "AOP Code",
            "Design Type",
            "PK Size",
            "MRP Price",
            "Characteristic Value",
            "Length",
            "Width",
            "Hight",
            "Volume",
            "Net Weight",
            "Gross Weight",
            "Pallet Size",
            "Weight (KG)",
            "Season",
            "Velocity",
            // Optional storage overrides; blank = the AOP Description's value.
            "Storage Rule",
            "Highest Rack Level",
            "Floor Pallet Size"
        ];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("MaterialMaster");

        for (var c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        var samples = new object[][]
        {
            [40019311, "GK ADV FAST CARD PO10 P480 M10 CSD", "GK", "FAST CARD", "GGAF1", 480, 10, "GGAF1", 41.7, 23.9, 22.4, 22325, 0.08, 0.152, 20, 3.04, "Rainy", "FastMoving", "", "", ""],
            [40031422, "GodprotektMagicHwNEEM 99.9%9gCombiM40P48", "Magic", "PROTEKT COMBI", "MPHRCN", 48, 40, "MPHRCN", 54, 24, 33, 42768, 0.08, 0.152, 20, 3.04, "Summer", "FastMoving", "Floor only", "", 30],
            [40034354, "HIT CIK 125ML MRP75 P90", "Hit", "HIT CIK SMALL PACK", "SHAC1", 90, 75, "SHAC1", 50, 29.3, 34, 49810, 0.08, 0.152, 40, 6.08, "Rainy", "FastMoving", "Rack and floor", "Level 2 (-03)", 60]
        };

        for (var r = 0; r < samples.Length; r++)
        {
            for (var c = 0; c < samples[r].Length; c++)
            {
                ws.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(samples[r][c]);
            }
        }

        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteMaterialMaster(IReadOnlyList<MaterialDto> rows)
    {
        string[] headers =
        [
            "Material Code", "Description", "Brand Code", "AOP Code", "Design Type", "Characteristic Value", "Pack Size",
            "MRP", "Velocity", "Length (mm)", "Width (mm)", "Height (mm)", "Volume (mm3)",
            "Net Weight (kg)", "Gross Weight (kg)", "Box Weight (kg)", "Pallet Size",
            "Pallet Weight (kg)", "Preferred Zone", "Season", "Status",
            "Storage Rule", "Highest Rack Level", "Floor Pallet Size",
            "Storage Rule (applied)", "Highest Rack Level (applied)", "Floor Pallet Size (applied)", "Stack Norm"
        ];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Material Master");
        WriteHeader(ws, headers);

        var rowNumber = 2;
        foreach (var item in rows)
        {
            ws.Cell(rowNumber, 1).Value = item.MaterialNumber;
            ws.Cell(rowNumber, 2).Value = item.Description;
            ws.Cell(rowNumber, 3).Value = item.BrandCode ?? string.Empty;
            ws.Cell(rowNumber, 4).Value = item.AopCode ?? string.Empty;
            ws.Cell(rowNumber, 5).Value = item.DesignType;
            ws.Cell(rowNumber, 6).Value = item.CharacteristicValue ?? string.Empty;
            ws.Cell(rowNumber, 7).Value = item.PackSize;
            ws.Cell(rowNumber, 8).Value = item.MrpPrice;
            ws.Cell(rowNumber, 9).Value = item.MovementTypeName;
            ws.Cell(rowNumber, 10).Value = item.LengthMm;
            ws.Cell(rowNumber, 11).Value = item.WidthMm;
            ws.Cell(rowNumber, 12).Value = item.HeightMm;
            ws.Cell(rowNumber, 13).Value = item.VolumeMm3;
            ws.Cell(rowNumber, 14).Value = item.NetWeightKg;
            ws.Cell(rowNumber, 15).Value = item.GrossWeightKg;
            ws.Cell(rowNumber, 16).Value = item.BoxWeightKg;
            ws.Cell(rowNumber, 17).Value = item.PalletCapacityBoxes;
            ws.Cell(rowNumber, 18).Value = item.PalletWeightKg;
            ws.Cell(rowNumber, 19).Value = item.PreferredZoneTypeName is null
                ? "No preference"
                : item.PreferredZoneTypeName + (item.RequirePreferredZone ? " (required)" : string.Empty);
            ws.Cell(rowNumber, 20).Value = item.SeasonName;
            ws.Cell(rowNumber, 21).Value = item.IsActive ? "Active" : "Inactive";
            // The material's own overrides (blank = from the AOP Description), then what applies after inheritance.
            ws.Cell(rowNumber, 22).Value = StorageRuleFields.ModeText(item.StorageMode) ?? string.Empty;
            ws.Cell(rowNumber, 23).Value = StorageRuleFields.LevelText(item.MaxRackLevel) ?? string.Empty;
            if (item.FloorPalletCapacityBoxes is { } ownFloor) ws.Cell(rowNumber, 24).Value = ownFloor;
            ws.Cell(rowNumber, 25).Value = StorageRuleFields.ModeText(item.EffectiveStorageMode);
            ws.Cell(rowNumber, 26).Value = StorageRuleFields.LevelText(item.EffectiveMaxRackLevel) ?? "No limit";
            ws.Cell(rowNumber, 27).Value = item.EffectiveFloorPalletCapacityBoxes is { } floor ? floor : "Material pallet size";
            ws.Cell(rowNumber, 28).Value = item.StackNorm;
            rowNumber++;
        }

        ws.Column(1).Style.NumberFormat.Format = "0";
        ws.Column(8).Style.NumberFormat.Format = "0.00";
        ws.Columns(10, 16).Style.NumberFormat.Format = "0.000";
        ws.Column(18).Style.NumberFormat.Format = "0.000";
        ws.SheetView.FreezeRows(1);
        ws.RangeUsed()?.SetAutoFilter();
        ws.Columns().AdjustToContents(8, 45);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public IReadOnlyList<ExcelTableRow> ReadTable(Stream fileStream, string firstHeader)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();
        var headerRow = FindHeaderRow(ws, firstHeader);
        if (!ws.Cell(headerRow, 1).GetString().Contains(firstHeader, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The sheet must have a header row starting with \"{firstHeader}\". Download the sample format.");
        }

        var lastColumn = ws.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 1;
        var headers = Enumerable.Range(1, lastColumn).Select(c => ws.Cell(headerRow, c).GetString().Trim()).ToList();
        var rows = new List<ExcelTableRow>();
        for (var row = headerRow + 1; !string.IsNullOrWhiteSpace(ws.Cell(row, 1).GetString()); row++)
        {
            var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < headers.Count; c++)
            {
                if (headers[c].Length > 0)
                {
                    cells.TryAdd(headers[c], ws.Cell(row, c + 1).GetFormattedString().Trim());
                }
            }

            rows.Add(new ExcelTableRow(row, cells));
        }

        return rows;
    }

    public IReadOnlyList<LocationImportRow> ReadLocationMaster(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();

        var headerRow = FindHeaderRow(ws, "Location Code");
        var rows = new List<LocationImportRow>();

        var row = headerRow + 1;
        while (true)
        {
            var locationCode = ws.Cell(row, 1).GetString().Trim();
            if (string.IsNullOrWhiteSpace(locationCode))
            {
                break;
            }

            rows.Add(new LocationImportRow(
                LocationCode: locationCode,
                FlatLabel: NullIfEmpty(ws.Cell(row, 2).GetString()),
                LocationTypeCode: NullIfEmpty(ws.Cell(row, 5).GetString()) ?? LocationTypeCodes.Rack,
                LocationSubtypeCode: NullIfEmpty(ws.Cell(row, 6).GetString()) ?? LocationSubtypeCodes.Good,
                ZoneTypeCode: ParseZoneTypeCode(ws.Cell(row, 7).GetString()),
                DistancePriority: ReadInt(ws.Cell(row, 8), 100),
                MaxPallets: ReadInt(ws.Cell(row, 9), 2),
                IsActive: ParseActive(ws.Cell(row, 10).GetString()),
                RowNumber: row));

            row++;
        }

        return rows;
    }

    public byte[] WriteLocationMasterTemplate()
    {
        string[] headers =
        [
            "Location Code",
            "Flat Label",
            "Level",
            "Column",
            "Location Type",
            "Location Subtype",
            "Zone Type",
            "Distance Priority",
            "Max Pallets",
            "Active"
        ];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Location Master");
        WriteHeader(ws, headers);

        var samples = new object[][]
        {
            ["A-01-01", "A1", "Ground", 1, "Rack", "Good", "Fast", 1, 2, "Active"],
            ["A-02-01", "A2", "Ground", 2, "Rack", "Hold", "DispatchNear", 2, 2, "Inactive"]
        };

        for (var r = 0; r < samples.Length; r++)
        {
            for (var c = 0; c < samples[r].Length; c++)
            {
                ws.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(samples[r][c]);
            }
        }

        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteAopLocationPreferences(IReadOnlyList<AopDescriptionLocationPreferenceDto> rows)
    {
        string[] headers = ["AOP Code", "AOP Description", "Warehouse", "Rack", "Location From", "Location To", "Status", "Priority", "Location Type", "Rule Warning"];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("AOP Location Preferences");
        WriteHeader(ws, headers);

        var rowNum = 2;
        foreach (var item in rows)
        {
            ws.Cell(rowNum, 1).Value = item.AopCode;
            ws.Cell(rowNum, 2).Value = item.AopDescription;
            ws.Cell(rowNum, 3).Value = item.WarehouseCode;
            ws.Cell(rowNum, 4).Value = item.RackCode;
            ws.Cell(rowNum, 5).Value = item.FromLocationCode;
            ws.Cell(rowNum, 6).Value = item.ToLocationCode;
            ws.Cell(rowNum, 7).Value = item.IsActive ? "Active" : "Inactive";
            ws.Cell(rowNum, 8).Value = item.Priority;
            ws.Cell(rowNum, 9).Value = item.LocationTypeName;
            ws.Cell(rowNum, 10).Value = item.RuleWarning ?? string.Empty;
            rowNum++;
        }

        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteLocationStockReport(IReadOnlyList<LocationStockReportRowDto> rows)
    {
        string[] headers =
            ["Pallet Position", "Material Code", "Material Description", "AOP Description", "Design Type", "MFG Month", "Stock Qty", "Capacity", "In-stock", "GIT-IN", "GIT-OUT", "Location Type", "Pallets Used", "Max Pallets"];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Location Stock");
        WriteHeader(ws, headers);

        var rowNum = 2;
        foreach (var item in rows)
        {
            ws.Cell(rowNum, 1).Value = item.LocationCode;
            if (item.MaterialCode is long materialCode)
            {
                ws.Cell(rowNum, 2).Value = materialCode;
                ws.Cell(rowNum, 3).Value = item.MaterialDescription ?? string.Empty;
                ws.Cell(rowNum, 4).Value = item.AopDescription ?? string.Empty;
                ws.Cell(rowNum, 5).Value = item.DesignType ?? string.Empty;
                ws.Cell(rowNum, 6).Value = item.Pkm is int pkm ? MfgMonthParser.Format(pkm) : string.Empty;
                ws.Cell(rowNum, 7).Value = item.StockQty;
                if (item.Capacity is int capacity)
                    ws.Cell(rowNum, 8).Value = capacity;
                ws.Cell(rowNum, 9).Value = item.InStockQty;
                ws.Cell(rowNum, 10).Value = item.GitInQty;
                ws.Cell(rowNum, 11).Value = item.GitOutQty;
            }
            else
            {
                ws.Cell(rowNum, 7).Value = 0;
            }

            // Appended columns (older readers of this file keep their column positions).
            ws.Cell(rowNum, 12).Value = item.LocationType ?? string.Empty;
            if (item.PalletsUsed is int palletsUsed)
                ws.Cell(rowNum, 13).Value = palletsUsed;
            if (item.MaxPallets is int maxPallets)
                ws.Cell(rowNum, 14).Value = maxPallets;

            rowNum++;
        }

        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteLocationMaster(IReadOnlyList<PalletPositionDto> rows)
    {
        string[] headers =
        [
            "Location Code",
            "Flat Label",
            "Level",
            "Column",
            "Location Type",
            "Location Subtype",
            "Zone Type",
            "Distance Priority",
            "Max Pallets",
            "Active",
            "Occupied Boxes",
            "Capacity Boxes",
            "Free Boxes"
        ];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Location Master");
        WriteHeader(ws, headers);

        var rowNum = 2;
        foreach (var item in rows)
        {
            ws.Cell(rowNum, 1).Value = item.LocationCode;
            ws.Cell(rowNum, 2).Value = item.FlatLabel;
            ws.Cell(rowNum, 3).Value = item.Level == 1 ? "Ground" : (item.Level - 1).ToString();
            ws.Cell(rowNum, 4).Value = item.Column;
            ws.Cell(rowNum, 5).Value = item.LocationTypeCode;
            ws.Cell(rowNum, 6).Value = item.LocationSubtypeCode;
            ws.Cell(rowNum, 7).Value = item.ZoneTypeCode;
            ws.Cell(rowNum, 8).Value = item.DistancePriority;
            ws.Cell(rowNum, 9).Value = item.MaxPallets;
            ws.Cell(rowNum, 10).Value = item.IsActive ? "Active" : "Inactive";
            ws.Cell(rowNum, 11).Value = item.OccupiedBoxes;
            // Capacity depends on whichever material occupies this location (a position only
            // ever holds one material at a time); blank when the location is empty.
            ws.Cell(rowNum, 12).Value = XLCellValue.FromObject(item.CapacityBoxes);
            ws.Cell(rowNum, 13).Value = XLCellValue.FromObject(item.FreeBoxes);
            rowNum++;
        }

        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteInwardUploadTemplate()
    {
        string[] headers = ["Material Code", "Total Stock in CFB(qty)", "Mfg Year", "Mfg Month"];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Inward Upload");
        WriteHeader(ws, headers);

        var samples = new object[][]
        {
            [40000015, 8, 2010, "MAR"],
            [40000015, 12, 2010, "APR"],
            [40000015, 16, 2010, "MAY"]
        };

        for (var r = 0; r < samples.Length; r++)
        {
            for (var c = 0; c < samples[r].Length; c++)
            {
                ws.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(samples[r][c]);
            }
        }

        ws.Column(1).Style.NumberFormat.Format = "0";
        ws.Column(2).Style.NumberFormat.Format = "0.000";
        ws.Column(3).Style.NumberFormat.Format = "0";

        // A dropdown restricted to the same MMM codes MfgMonthParser accepts, covering the sample
        // rows plus plenty of room for the user's own rows below them. An inline list validation's
        // formula must be a literal quoted string ("JAN,FEB,...") - without the surrounding quotes,
        // Excel treats the unquoted text as a range/name reference it can't resolve, and the
        // dropdown renders with no items instead of erroring.
        const int lastMonthDropdownRow = 200;
        ws.Range(2, 4, lastMonthDropdownRow, 4)
            .CreateDataValidation()
            .List("\"JAN,FEB,MAR,APR,MAY,JUN,JUL,AUG,SEP,OCT,NOV,DEC\"", true);

        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public IReadOnlyList<InwardImportRow> ReadInwardUpload(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();

        var headerRow = FindHeaderRow(ws, "Material Code");
        var rows = new List<InwardImportRow>();
        var errors = new List<string>();
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? headerRow;

        for (var row = headerRow + 1; row <= lastRow; row++)
        {
            var materialCell = ws.Cell(row, 1);
            var quantityCell = ws.Cell(row, 2);
            var yearCell = ws.Cell(row, 3);
            var monthCell = ws.Cell(row, 4);

            if (materialCell.IsEmpty() && quantityCell.IsEmpty() && yearCell.IsEmpty() && monthCell.IsEmpty())
            {
                continue;
            }

            var rowErrors = new List<string>();
            if (!materialCell.TryGetValue(out long materialCode) || materialCode <= 0)
                rowErrors.Add("Material Code must be a positive whole number");

            if (!quantityCell.TryGetValue(out decimal quantityBoxes) || quantityBoxes <= 0)
                rowErrors.Add("Total Stock in CFB(qty) must be greater than zero");
            else if (!decimal.IsInteger(quantityBoxes))
                rowErrors.Add("Total Stock in CFB(qty) must be a whole number (no decimals)");

            if (!yearCell.TryGetValue(out int mfgYear) || mfgYear is < 1900 or > 9999)
                rowErrors.Add("Mfg Year must be a valid four-digit year");

            var mfgMonth = monthCell.GetString().Trim();
            var mfgMonthText = $"{mfgMonth}|{mfgYear}";
            if (string.IsNullOrWhiteSpace(mfgMonth) || !MfgMonthParser.TryParse(mfgMonthText, out _))
                rowErrors.Add("Mfg Month must be JAN through DEC");

            if (rowErrors.Count > 0)
            {
                errors.Add($"Row {row}: {string.Join("; ", rowErrors)}.");
                continue;
            }

            rows.Add(new InwardImportRow(
                MaterialCode: materialCode,
                QuantityBoxes: quantityBoxes,
                MfgMonthText: mfgMonthText,
                RowNumber: row));
        }

        if (errors.Count > 0)
            throw new InvalidOperationException($"The inward workbook contains invalid data. {string.Join(" ", errors.Take(10))}");

        if (rows.Count == 0)
            throw new InvalidOperationException(
                "No inward rows were found. Enter data below the header using Material Code, " +
                "a whole-number box quantity, Mfg Year, and Mfg Month.");

        return rows;
    }

    private const int InwardWorkbookHeaderRow = 8;

    public IReadOnlyList<InwardSheetUploadData> ReadInwardWorkbook(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var results = new List<InwardSheetUploadData>();

        foreach (var ws in workbook.Worksheets)
        {
            var isOrderSheet = ws.Cell(InwardWorkbookHeaderRow, 1).GetString()
                .Contains("Code", StringComparison.OrdinalIgnoreCase);

            if (!isOrderSheet)
            {
                results.Add(new InwardSheetUploadData(ws.Name, false, [], null, null, null, null, []));
                continue;
            }

            var lrNumber = NullIfEmpty(ws.Cell(2, 4).GetString());
            var vehicleNumber = NullIfEmpty(ws.Cell(3, 4).GetString());
            var receivedFrom = NullIfEmpty(ws.Cell(5, 6).GetString());
            var existingGrnReference = NullIfEmpty(ws.Cell(2, 5).GetString());

            var pkmColumn = FindHeaderColumn(ws, InwardWorkbookHeaderRow, "Pkd/Batch") ?? 6;
            var rows = new List<InwardImportRow>();
            var rowsMissingPkm = new List<int>();
            var unreadableRows = new List<InwardUnsavedLineInput>();
            for (var row = InwardWorkbookHeaderRow + 1; ; row++)
            {
                var codeCell = ws.Cell(row, 1);
                var codeText = codeCell.GetString().Trim();

                if (codeText.Contains("Remark", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                // Real sheets interrupt the data table with the occasional blank row, or a
                // repeated mini-header row if the client manually appended more lines past the
                // printed footer. Neither is a Code, and neither is "Remark" (the true end of this
                // sheet's data), so keep scanning forward instead of stopping here.
                if (ws.LastRowUsed() is { } lastRowUsed && row > lastRowUsed.RowNumber())
                {
                    break;
                }
                if (codeText.Length == 0 || !long.TryParse(codeText, out var materialCode) || materialCode <= 0)
                {
                    // A row with a code-like entry that is not a material number, but with boxes against it, would
                    // otherwise vanish from the GRN. Record it. Blank rows, repeated headers and total lines are not data.
                    if (codeText.Length > 0 && !LooksLikeNonDataRow(codeText))
                    {
                        var unreadableQuantity = ReadDecimal(ws.Cell(row, 3));
                        if (unreadableQuantity > 0)
                        {
                            unreadableRows.Add(new InwardUnsavedLineInput(
                                codeText, unreadableQuantity, $"Row {row}: \"{codeText}\" is not a valid material code.", row,
                                NullIfEmpty(ws.Cell(row, 2).GetString())));
                        }
                    }

                    continue;
                }

                var pkmText = ReadMfgMonthText(ws.Cell(row, pkmColumn));
                if (pkmText is null)
                {
                    rowsMissingPkm.Add(row);
                }

                rows.Add(new InwardImportRow(
                    MaterialCode: materialCode,
                    QuantityBoxes: ReadDecimal(ws.Cell(row, 3)),
                    MfgMonthText: pkmText ?? string.Empty,
                    RowNumber: row,
                    Description: NullIfEmpty(ws.Cell(row, 2).GetString())));
            }

            results.Add(new InwardSheetUploadData(ws.Name, true, rows, vehicleNumber, lrNumber, receivedFrom, existingGrnReference, rowsMissingPkm,
                ReadInwardHeaderBlock(ws).ToJson(), unreadableRows));
        }

        return results;
    }

    public (byte[] File, int Rows) BuildInwardWorkbookFromPaste(string pastedText)
    {
        var grid = ParseClipboardGrid(pastedText).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        if (grid.Count == 0)
        {
            throw new InvalidOperationException("Nothing was pasted.");
        }

        // A header row is recognised by a first cell that is not a material number; columns are then found by their labels, otherwise by position
        // (Code, Description, Qty, then Pkd/Batch when there is a fourth column).
        var head = grid[0];
        var hasHeader = !long.TryParse(head[0].Trim(), out _);
        int Find(Func<string, bool> match, int fallback)
        {
            if (!hasHeader) return fallback;
            for (var i = 0; i < head.Count; i++) if (match(head[i].Trim().ToLowerInvariant())) return i;
            return fallback;
        }

        var codeCol = Find(h => h.Contains("code") || h.Contains("material") || h.Contains("sku"), 0);
        var descCol = Find(h => h.Contains("desc"), 1);
        var qtyCol = Find(h => h.Contains("qty") || h.Contains("quant") || h.Contains("box"), 2);
        var pkmCol = Find(h => h.Contains("pkd") || h.Contains("batch") || h.Contains("pkm") || h.Contains("mfg"), hasHeader ? -1 : (grid.Max(r => r.Count) >= 4 ? 3 : -1));

        string Cell(List<string> r, int c) => c >= 0 && c < r.Count ? r[c].Trim() : string.Empty;

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Pasted");
        ws.Cell(InwardWorkbookHeaderRow, 1).Value = "Code";
        ws.Cell(InwardWorkbookHeaderRow, 2).Value = "Description";
        ws.Cell(InwardWorkbookHeaderRow, 3).Value = "Qty";
        ws.Cell(InwardWorkbookHeaderRow, 6).Value = "Pkd/Batch";

        var row = InwardWorkbookHeaderRow + 1;
        foreach (var line in grid.Skip(hasHeader ? 1 : 0))
        {
            var code = Cell(line, codeCol);
            if (long.TryParse(code, out var codeNumber)) ws.Cell(row, 1).Value = codeNumber; else ws.Cell(row, 1).Value = code;
            ws.Cell(row, 2).Value = Cell(line, descCol);
            var qty = Cell(line, qtyCol).Replace(",", "");
            if (decimal.TryParse(qty, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var qtyNumber)) ws.Cell(row, 3).Value = qtyNumber; else ws.Cell(row, 3).Value = qty;
            var pkm = Cell(line, pkmCol);
            if (pkm.Length > 0) ws.Cell(row, 6).Value = pkm;
            row++;
        }

        var dataRows = row - (InwardWorkbookHeaderRow + 1);
        ws.Cell(row + 1, 1).Value = "Remark";
        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return (ms.ToArray(), dataRows);
    }

    private static bool LooksLikeNonDataRow(string codeText) =>
        new[] { "code", "total", "remark", "sr", "s.no", "sum" }
            .Any(marker => codeText.Contains(marker, StringComparison.OrdinalIgnoreCase));

    /// <summary>The first seven rows of an order sheet, as the client typed them (display text, so dates
    /// read as "02/11/26"), plus the merged ranges inside those rows. Repeated at the top of the GRN
    /// Excel download - see <see cref="WriteUploadHeaderBlock"/>.</summary>
    private static InwardUploadHeaderBlock ReadInwardHeaderBlock(IXLWorksheet ws)
    {
        var lastColumn = Math.Clamp(ws.LastColumnUsed()?.ColumnNumber() ?? 6, 6, 12);
        var rows = new List<IReadOnlyList<string>>();
        for (var r = 1; r <= InwardUploadHeaderBlock.RowCount; r++)
        {
            var cells = new List<string>(lastColumn);
            for (var c = 1; c <= lastColumn; c++)
            {
                cells.Add(ws.Cell(r, c).GetFormattedString().Trim());
            }
            rows.Add(cells);
        }

        var merges = ws.MergedRanges
            .Where(m => m.RangeAddress.LastAddress.RowNumber <= InwardUploadHeaderBlock.RowCount)
            .Select(m => m.RangeAddress.ToStringRelative())
            .ToList();
        return new InwardUploadHeaderBlock(rows, merges);
    }

    /// <summary>Sample workbook for the multi-sheet Inward upload (<see cref="ReadInwardWorkbook"/>):
    /// one sheet, laid out at the exact fixed cells that reader expects - LR No at D2, Vehicle No
    /// at D3, Received From at F5, an (initially blank) GRN Reference Number placeholder at E2, the
    /// "Code" table header at row 8, three sample data rows (including a sample Pkd/Batch value,
    /// since - unlike Pullout's PKM - this one is required for every row or the whole sheet is
    /// skipped), and a "Remark" footer marking the end of data.</summary>
    public byte[] WriteInwardWorkbookSampleTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("UNLOADING SHEET");

        ws.Column(1).Width = 16;
        ws.Column(2).Width = 42;
        ws.Column(3).Width = 12;
        ws.Column(4).Width = 16;
        ws.Column(5).Width = 14;
        ws.Column(6).Width = 14;

        var samples = new (long Code, string Description, decimal Qty, string Pkm)[]
        {
            (40034354, "Sample material A", 40, "MAR|2026"),
            (40058047, "Sample material B", 20, "MAR|2026"),
            (50010001, "Sample material C", 10, "APR|2026")
        };
        const int firstDataRow = 9;
        var footerStartRow = Math.Max(24, firstDataRow + samples.Length + 1);
        var lastRow = footerStartRow + 6;

        var whole = ws.Range(1, 1, lastRow, 6);
        whole.Style.Font.FontName = "Arial";
        whole.Style.Font.FontSize = 10;
        whole.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        whole.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        whole.Style.Border.OutsideBorderColor = XLColor.FromHtml("#222222");
        whole.Style.Border.InsideBorderColor = XLColor.FromHtml("#222222");
        whole.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        for (var r = 1; r <= 8; r++) ws.Row(r).Height = 21;

        void Label(int row, int col, string text)
        {
            ws.Cell(row, col).Value = text;
            ws.Cell(row, col).Style.Font.Bold = true;
        }

        ws.Range(1, 1, 1, 6).Merge();
        ws.Cell(1, 1).Value = "UNLOADING SHEET";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        Label(2, 1, "Invoice No:-");
        Label(2, 3, "LR NO :-");
        // D2 left blank for the client to fill in - value at D2 is the LR No, required by
        // ReadInwardWorkbook.
        ws.Cell(2, 5).CreateComment().AddText(
            "GRN Reference Number - once this sheet has been processed, paste the GRN Reference " +
            "Number you were given here. Re-uploading this workbook will then skip this sheet " +
            "instead of creating a duplicate GRN.");

        Label(3, 1, "Invoice Date:-");
        Label(3, 3, "Vehicle No:-"); // value at D3 - required by ReadInwardWorkbook
        Label(3, 5, "Plan");

        Label(5, 1, "TRANSPORT");
        Label(5, 3, "Unloading Check List");
        Label(5, 5, "Received from:"); // value at F5 - required by ReadInwardWorkbook

        Label(6, 1, "DOCK No");
        Label(6, 3, "Start Time :-");
        Label(6, 5, "Sup Name:");

        Label(7, 1, "Date:-");
        Label(7, 3, "End Time :-");

        string[] columnHeaders = ["Code", "Desc", "Qty", "Inbound Delv No", "Physical Qty", "Pkd/Batch"];
        for (var c = 0; c < columnHeaders.Length; c++)
        {
            Label(8, c + 1, columnHeaders[c]);
        }

        for (var i = 0; i < samples.Length; i++)
        {
            var row = firstDataRow + i;
            ws.Row(row).Height = 20;
            ws.Cell(row, 1).Value = samples[i].Code;
            ws.Cell(row, 1).Style.NumberFormat.Format = "@";
            ws.Cell(row, 2).Value = samples[i].Description;
            ws.Cell(row, 3).Value = samples[i].Qty;
            ws.Cell(row, 3).Style.NumberFormat.Format = "0";
            ws.Cell(row, 6).Value = samples[i].Pkm;
        }

        var remarkRow = footerStartRow;
        Label(remarkRow, 1, "Remark");
        Label(remarkRow, 2, "Product Code / Description");
        Label(remarkRow, 3, "Damage");
        Label(remarkRow, 4, "Shortage");
        Label(remarkRow, 5, "Outer CFB");
        Label(remarkRow, 6, "Interchange");
        ws.Row(remarkRow).Height = 21;

        var signRow = remarkRow + 4;
        Label(signRow, 1, "Supervisor Sign");
        Label(signRow, 3, "Driver Sign");
        ws.Row(signRow).Height = 21;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WritePulloutUploadTemplate(IReadOnlyList<string> plantNames)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Loading Sheet");

        var samples = new (long Code, string Description, decimal DelQty)[]
        {
            (40034354, "Sample material A", 40),
            (40058047, "Sample material B", 20),
            (50010001, "Sample material C", 10)
        };

        BuildLoadingSheetLayout(ws, indent: null, date: null, destination: null, fields: null, dataRowCount: samples.Length);

        for (var i = 0; i < samples.Length; i++)
        {
            WriteLoadingSheetDataRow(ws, LoadingSheetFirstDataRow + i, samples[i].Code, samples[i].Description, samples[i].DelQty, priority: null, remarks: null);
        }

        // Destination is a convenience dropdown only - never validated on import (see
        // ReadPulloutUpload/SubmitPullout). An inline list formula is capped at 255 characters by
        // Excel, which a few dozen plant names can exceed, so the list lives on a hidden helper
        // sheet instead and the validation references that range.
        if (plantNames.Count > 0)
        {
            var lookupSheet = workbook.Worksheets.Add("PlantNameLookup");
            for (var i = 0; i < plantNames.Count; i++)
            {
                lookupSheet.Cell(i + 1, 1).Value = plantNames[i];
            }
            lookupSheet.Visibility = XLWorksheetVisibility.VeryHidden;

            ws.Cell(7, 2).CreateDataValidation().List(lookupSheet.Range(1, 1, plantNames.Count, 1), true);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>Sample workbook for the multi-sheet upload (<see cref="ReadPulloutWorkbook"/>):
    /// one sheet, laid out at the exact fixed cells that reader expects - Vehicle No at B9,
    /// Destination at B10, an (initially blank) Pick Reference Number placeholder at H10, the
    /// "Code" table header at row 12, three sample data rows, and a "Driver Sign" footer marking
    /// the end of data. The client adds one more sheet like this per order through the day and
    /// re-uploads the whole workbook; H10 gets filled in by the client once a sheet comes back with
    /// a Pick Reference Number, so a later re-upload of that same sheet is recognized as already
    /// done instead of creating a duplicate pullout.</summary>
    public byte[] WritePulloutWorkbookSampleTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Loading Sheet");

        ws.Column(1).Width = 15;
        ws.Column(2).Width = 65;
        ws.Column(3).Width = 11;
        ws.Column(4).Width = 11;
        ws.Column(5).Width = 11;
        ws.Column(6).Width = 11;
        ws.Column(7).Width = 12;
        ws.Column(8).Width = 21;

        var samples = new (long Code, string Description, decimal DelQty)[]
        {
            (40034354, "Sample material A", 40),
            (40058047, "Sample material B", 20),
            (50010001, "Sample material C", 10)
        };
        const int firstDataRow = 13;
        var footerStartRow = Math.Max(23, firstDataRow + samples.Length + 1);
        var lastRow = footerStartRow + 8;

        var whole = ws.Range(1, 1, lastRow, 8);
        whole.Style.Font.FontName = "Arial";
        whole.Style.Font.FontSize = 10;
        whole.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        whole.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        whole.Style.Border.OutsideBorderColor = XLColor.FromHtml("#222222");
        whole.Style.Border.InsideBorderColor = XLColor.FromHtml("#222222");
        whole.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        for (var r = 1; r <= 4; r++) ws.Row(r).Height = 18;
        for (var r = 5; r <= 12; r++) ws.Row(r).Height = 21;

        void Centered(int row, string text, bool big = false)
        {
            ws.Range(row, 1, row, 8).Merge();
            ws.Cell(row, 1).Value = text;
            ws.Cell(row, 1).Style.Font.Bold = true;
            ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            if (big) ws.Cell(row, 1).Style.Font.FontSize = 15;
        }

        void Label(int row, int col, string text)
        {
            ws.Cell(row, col).Value = text;
            ws.Cell(row, col).Style.Font.Bold = true;
        }

        Centered(5, "GODREJ CONSUMER PRODUCTS LTD");
        Centered(6, "C/O RPM Logistics Pvt Ltd. Add- E - 2  Vadpa Village BHIWANDI-421302");

        ws.Cell(7, 1).Value = "Loading Sheet";
        ws.Cell(7, 1).Style.Font.Bold = true;
        ws.Cell(7, 1).Style.Font.FontSize = 15;
        Label(7, 3, "GATE NO:");
        Label(7, 5, "Plan Time:");

        Label(8, 1, "Transport Name"); // value at B8
        Label(8, 5, "Date");
        Label(8, 7, "Weight");
        // GATE NO's value sits one row below its row-7 label, same column C (FindLabeledValueBelow).

        Label(9, 1, "Vehicle no"); // value at B9 - required by ReadPulloutWorkbook
        Label(9, 5, "Start Time");
        Label(9, 7, "Volum");

        Label(10, 1, "Destination"); // value at B10 - required by ReadPulloutWorkbook
        Label(10, 5, "End Time");
        Label(10, 7, "Indent");
        // H10 left blank: fill this in with the Pick Reference Number once this sheet has been
        // pulled, so re-uploading the same workbook later skips it instead of creating a duplicate.
        ws.Cell(10, 8).CreateComment().AddText(
            "Pick Reference Number - once this sheet has been pulled, paste the Pick Reference " +
            "Number you were given here. Re-uploading this workbook will then skip this sheet " +
            "instead of creating a duplicate pullout.");

        Label(11, 1, "Driver No"); // value at B11
        // The Indent value (the client's own order/indent number, if any) sits one row below its
        // row-10 "Indent" label, same column G - same pattern as GATE NO.

        string[] columnHeaders = ["Code", "Description", "Del Qty", "Priority", "MRP", "PKD", "Load Qty", "Remarks"];
        for (var c = 0; c < columnHeaders.Length; c++)
        {
            Label(12, c + 1, columnHeaders[c]);
        }

        for (var i = 0; i < samples.Length; i++)
        {
            WriteLoadingSheetDataRow(ws, firstDataRow + i, samples[i].Code, samples[i].Description, samples[i].DelQty, priority: null, remarks: null);
        }

        WriteLoadingSheetFooter(ws, footerStartRow);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public (IReadOnlyList<PulloutImportRow> Rows, PulloutLoadingSheetFieldsDto HeaderFields, string? IndentText) ReadPulloutUpload(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();

        var headerRow = FindHeaderRow(ws, "Code", maxRow: 20);
        var plantName = FindLabeledValue(ws, headerRow, "Destination");
        // Our own downloaded Loading Sheet puts the Indent value in the next column, same row
        // (merged cell) - checked first. The client's own native sheet instead puts it one row
        // below the "Indent" label, same column (the same layout "GATE NO" uses) - the fallback.
        var indentText = FindLabeledValue(ws, headerRow, "Indent") ?? FindIndentValueBelowLabel(ws, headerRow);
        var headerFields = new PulloutLoadingSheetFieldsDto(
            TransportName: FindLabeledValue(ws, headerRow, "Transport"),
            VehicleNumber: FindLabeledValue(ws, headerRow, "Vehicle no"),
            GateNumber: FindLabeledValueBelow(ws, headerRow, "GATE NO"),
            DriverNumber: FindLabeledValue(ws, headerRow, "Driver No"),
            PlanTime: FindLabeledValue(ws, headerRow, "Plan Time:"),
            DateText: FindLabeledValue(ws, headerRow, "Date"),
            StartTime: FindLabeledValue(ws, headerRow, "Start Time"),
            EndTime: FindLabeledValue(ws, headerRow, "End Time"),
            WeightText: FindTextStartingWith(ws, headerRow, "Weight"),
            VolumeText: FindTextStartingWith(ws, headerRow, "Volume"));

        var rows = new List<PulloutImportRow>();

        var row = headerRow + 1;
        while (true)
        {
            var cellA = ws.Cell(row, 1);
            if (cellA.IsEmpty() || !cellA.TryGetValue(out long materialCode) || materialCode <= 0)
            {
                break;
            }

            rows.Add(new PulloutImportRow(
                MaterialCode: materialCode,
                QuantityBoxes: ReadDecimal(ws.Cell(row, 3)),
                RowNumber: row,
                PlantName: plantName,
                Priority: NullIfEmpty(ws.Cell(row, 4).GetString()),
                MaterialDescription: NullIfEmpty(ws.Cell(row, 2).GetString())));

            row++;
        }

        return (rows, headerFields, indentText);
    }

    /// <summary>Mirrors <see cref="ReadPulloutUpload"/> exactly - same column positions, same
    /// labeled-field scan - but reads a parsed clipboard grid instead of an <see cref="IXLCell"/>
    /// grid, for a Loading Sheet pasted straight from Excel instead of uploaded as a file.</summary>
    public (IReadOnlyList<PulloutImportRow> Rows, PulloutLoadingSheetFieldsDto HeaderFields, string? IndentText) ReadPulloutPaste(string pastedText)
    {
        var grid = ParseClipboardGrid(pastedText);

        var headerRow = FindHeaderRowInGrid(grid, "Code", maxRow: 20);
        var plantName = FindLabeledValueInGrid(grid, headerRow, "Destination");
        // See the matching comment in ReadPulloutUpload - same-row (our own download format)
        // checked first, falling back to one-row-below (the client's native sheet format).
        var indentText = FindLabeledValueInGrid(grid, headerRow, "Indent") ?? FindIndentValueBelowLabelInGrid(grid, headerRow);
        var headerFields = new PulloutLoadingSheetFieldsDto(
            TransportName: FindLabeledValueInGrid(grid, headerRow, "Transport"),
            VehicleNumber: FindLabeledValueInGrid(grid, headerRow, "Vehicle no"),
            GateNumber: FindLabeledValueBelowInGrid(grid, headerRow, "GATE NO"),
            DriverNumber: FindLabeledValueInGrid(grid, headerRow, "Driver No"),
            PlanTime: FindLabeledValueInGrid(grid, headerRow, "Plan Time:"),
            DateText: FindLabeledValueInGrid(grid, headerRow, "Date"),
            StartTime: FindLabeledValueInGrid(grid, headerRow, "Start Time"),
            EndTime: FindLabeledValueInGrid(grid, headerRow, "End Time"),
            WeightText: FindTextStartingWithInGrid(grid, headerRow, "Weight"),
            VolumeText: FindTextStartingWithInGrid(grid, headerRow, "Volume"));

        var rows = new List<PulloutImportRow>();

        var row = headerRow + 1;
        while (true)
        {
            var codeText = GridCell(grid, row, 1).Trim();
            if (codeText.Length == 0 || !long.TryParse(codeText, out var materialCode) || materialCode <= 0)
            {
                break;
            }

            var qtyText = GridCell(grid, row, 3).Trim();
            decimal.TryParse(qtyText, out var quantity);

            rows.Add(new PulloutImportRow(
                MaterialCode: materialCode,
                QuantityBoxes: quantity,
                RowNumber: row,
                PlantName: plantName,
                Priority: NullIfEmpty(GridCell(grid, row, 4)),
                MaterialDescription: NullIfEmpty(GridCell(grid, row, 2))));

            row++;
        }

        return (rows, headerFields, indentText);
    }

    private const int PulloutWorkbookHeaderRow = 12;

    public IReadOnlyList<PulloutSheetUploadData> ReadPulloutWorkbook(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var results = new List<PulloutSheetUploadData>();

        foreach (var ws in workbook.Worksheets)
        {
            var isOrderSheet = ws.Cell(PulloutWorkbookHeaderRow, 1).GetString()
                .Contains("Code", StringComparison.OrdinalIgnoreCase);

            if (!isOrderSheet)
            {
                results.Add(new PulloutSheetUploadData(ws.Name, false, [], new PulloutLoadingSheetFieldsDto(), null, null, null));
                continue;
            }

            var destination = NullIfEmpty(ws.Cell(10, 2).GetString());
            var vehicleNumber = NullIfEmpty(ws.Cell(9, 2).GetString());
            var existingPickReference = NullIfEmpty(ws.Cell(10, 8).GetString());

            var headerFields = new PulloutLoadingSheetFieldsDto(
                TransportName: FindLabeledValue(ws, PulloutWorkbookHeaderRow, "Transport"),
                VehicleNumber: vehicleNumber,
                GateNumber: FindLabeledValueBelow(ws, PulloutWorkbookHeaderRow, "GATE NO"),
                DriverNumber: FindLabeledValue(ws, PulloutWorkbookHeaderRow, "Driver No"),
                PlanTime: FindLabeledValue(ws, PulloutWorkbookHeaderRow, "Plan Time:"),
                DateText: FindLabeledValue(ws, PulloutWorkbookHeaderRow, "Date"),
                StartTime: FindLabeledValue(ws, PulloutWorkbookHeaderRow, "Start Time"),
                EndTime: FindLabeledValue(ws, PulloutWorkbookHeaderRow, "End Time"),
                WeightText: FindTextStartingWith(ws, PulloutWorkbookHeaderRow, "Weight"),
                VolumeText: FindTextStartingWith(ws, PulloutWorkbookHeaderRow, "Volume"));

            var rows = new List<PulloutImportRow>();
            for (var row = PulloutWorkbookHeaderRow + 1; ; row++)
            {
                var codeCell = ws.Cell(row, 1);
                var codeText = codeCell.GetString().Trim();

                if (codeText.Contains("Driver Sign", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                // Real sheets interrupt the data table with the occasional blank row, or - after
                // the client manually appends more lines past the printed footer - a repeated
                // mini-header row. Neither is a Code, and neither is "Driver Sign" (the true end of
                // this sheet's data), so keep scanning forward instead of stopping here.
                if (ws.LastRowUsed() is { } lastRowUsed && row > lastRowUsed.RowNumber())
                {
                    break;
                }
                if (codeText.Length == 0 || !long.TryParse(codeText, out var materialCode) || materialCode <= 0)
                {
                    continue;
                }

                rows.Add(new PulloutImportRow(
                    MaterialCode: materialCode,
                    QuantityBoxes: ReadDecimal(ws.Cell(row, 3)),
                    RowNumber: row,
                    PlantName: destination,
                    Priority: NullIfEmpty(ws.Cell(row, 4).GetString()),
                    MaterialDescription: NullIfEmpty(ws.Cell(row, 2).GetString())));
            }

            results.Add(new PulloutSheetUploadData(ws.Name, true, rows, headerFields, vehicleNumber, destination, existingPickReference));
        }

        return results;
    }

    /// <summary>Tokenizes text copied from Excel: cells separated by tab, rows by a line break. A
    /// cell containing a tab or line break of its own is wrapped by Excel in double quotes (with
    /// embedded quotes doubled), the same convention CSV uses - handled here so an Indent cell with
    /// our reference number and the client's own number on two lines (one Alt+Enter-separated
    /// cell) stays one cell instead of splitting into two spurious rows.</summary>
    private static List<List<string>> ParseClipboardGrid(string text)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;
        var i = 0;

        void EndField()
        {
            currentRow.Add(field.ToString());
            field.Clear();
        }

        void EndRow()
        {
            EndField();
            rows.Add(currentRow);
            currentRow = [];
        }

        while (i < text.Length)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                        continue;
                    }
                    inQuotes = false;
                    i++;
                    continue;
                }
                field.Append(c);
                i++;
                continue;
            }

            if (c == '"' && field.Length == 0)
            {
                inQuotes = true;
                i++;
                continue;
            }
            if (c == '\t')
            {
                EndField();
                i++;
                continue;
            }
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
                EndRow();
                i++;
                continue;
            }
            if (c == '\n')
            {
                EndRow();
                i++;
                continue;
            }
            field.Append(c);
            i++;
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            EndRow();
        }

        return rows;
    }

    private static string GridCell(List<List<string>> grid, int row, int col)
    {
        var r = row - 1;
        var c = col - 1;
        if (r < 0 || r >= grid.Count)
        {
            return string.Empty;
        }
        var line = grid[r];
        return c < 0 || c >= line.Count ? string.Empty : line[c];
    }

    /// <summary>Unlike <see cref="FindHeaderRow"/> (which falls back to row 1 for a file upload -
    /// safe there, since our own templates always carry a real header row, so that fallback is
    /// never actually exercised with real data), a paste is exactly as likely to be *just* the data
    /// rows with no "Code" header row at all - the client controls precisely what they select. If
    /// "Code" isn't found, this returns 0 so data parsing starts at row 1 instead of silently
    /// skipping it as a phantom header row.</summary>
    private static int FindHeaderRowInGrid(List<List<string>> grid, string firstColumnLabelContains, int maxRow)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            if (GridCell(grid, row, 1).Contains(firstColumnLabelContains, StringComparison.OrdinalIgnoreCase))
            {
                return row;
            }
        }

        return 0;
    }

    private static string? FindLabeledValueInGrid(List<List<string>> grid, int maxRow, string label)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            for (var col = 1; col <= 7; col++)
            {
                if (GridCell(grid, row, col).Trim().Equals(label, StringComparison.OrdinalIgnoreCase))
                {
                    return NullIfEmpty(GridCell(grid, row, col + 1));
                }
            }
        }

        return null;
    }

    private static string? FindLabeledValueBelowInGrid(List<List<string>> grid, int maxRow, string labelContains)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            for (var col = 1; col <= 8; col++)
            {
                if (GridCell(grid, row, col).Contains(labelContains, StringComparison.OrdinalIgnoreCase))
                {
                    return NullIfEmpty(GridCell(grid, row + 1, col));
                }
            }
        }

        return null;
    }

    /// <summary>See <see cref="FindIndentValueBelowLabel"/> - the grid-based (paste) equivalent.</summary>
    private static string? FindIndentValueBelowLabelInGrid(List<List<string>> grid, int headerRow)
    {
        for (var row = 1; row < headerRow; row++)
        {
            for (var col = 1; col <= 8; col++)
            {
                if (GridCell(grid, row, col).Contains("Indent", StringComparison.OrdinalIgnoreCase))
                {
                    var valueRow = row + 1;
                    return valueRow < headerRow ? NullIfEmpty(GridCell(grid, valueRow, col)) : null;
                }
            }
        }

        return null;
    }

    private static string? FindTextStartingWithInGrid(List<List<string>> grid, int maxRow, string prefix)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            for (var col = 1; col <= 8; col++)
            {
                var text = GridCell(grid, row, col).Trim();
                if (text.Length > 0 && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }
            }
        }

        return null;
    }

    public byte[] WritePulloutDownload(
        IReadOnlyList<PulloutDownloadRowDto> rows,
        PulloutLoadingSheetHeaderDto loadingSheetHeader,
        IReadOnlyList<PulloutLoadingSheetRowDto> loadingSheetRows)
    {
        using var workbook = new XLWorkbook();

        // Both sheets list rows alphabetically by material description (A-Z, case-insensitive). The sort is
        // stable (LINQ OrderBy), so rows with the same description keep their existing relative order.
        rows = rows.OrderBy(r => r.MaterialDescription?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase).ToList();
        loadingSheetRows = loadingSheetRows.OrderBy(r => r.MaterialDescription?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase).ToList();

        // Sheet 1: printable Picklist layout with the transport header followed by one row per
        // allocated pallet position. The underlying pick data and column order stay unchanged.
        var downloadSheet = workbook.Worksheets.Add("Pullout Download");
        BuildPicklistLayout(downloadSheet, loadingSheetHeader, rows.Count);
        var rowNum = PicklistFirstDataRow;
        foreach (var i in rows)
        {
            downloadSheet.Cell(rowNum, 1).Value = i.MaterialNumber.ToString();
            downloadSheet.Cell(rowNum, 1).Style.NumberFormat.Format = "@";
            downloadSheet.Cell(rowNum, 2).Value = i.MaterialDescription;
            downloadSheet.Cell(rowNum, 3).Value = i.QuantityBoxes;
            // "General" shows 40 / 28.5 - "0.###" would render whole numbers with a trailing dot ("40.").
            downloadSheet.Cell(rowNum, 3).Style.NumberFormat.Format = "General";
            downloadSheet.Cell(rowNum, 4).Value = i.MfgMonthLabel;
            downloadSheet.Cell(rowNum, 5).Value = i.PalletPositionCode;
            downloadSheet.Cell(rowNum, 6).Value = i.PlantName;
            rowNum++;
        }

        // Sheet 2: the GCPL Loading Sheet layout, Code/Description/Del Qty as requested and
        // Remarks set from each line's allocation outcome - every other data column (Priority,
        // MRP, PKD, Load Qty) stays blank, same as the original uploaded sheet.
        var loadingSheet = workbook.Worksheets.Add("Loading Sheet");
        BuildLoadingSheetLayout(loadingSheet,
            indent: loadingSheetHeader.ReferenceNumber,
            date: loadingSheetHeader.CreatedAt,
            destination: loadingSheetHeader.PlantName,
            fields: loadingSheetHeader.Fields,
            address: loadingSheetHeader.WarehouseAddress,
            dataRowCount: loadingSheetRows.Count);

        for (var i = 0; i < loadingSheetRows.Count; i++)
        {
            var line = loadingSheetRows[i];
            WriteLoadingSheetDataRow(loadingSheet, LoadingSheetFirstDataRow + i,
                line.MaterialNumber, line.MaterialDescription, line.DelQtyBoxes, line.Priority, DescribeAvailability(line.Status));
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private const int PicklistFirstDataRow = 11;

    private static void BuildPicklistLayout(
        IXLWorksheet ws,
        PulloutLoadingSheetHeaderDto header,
        int dataRowCount)
    {
        ws.ShowGridLines = false;
        ws.Column(1).Width = 17;
        ws.Column(2).Width = 52;
        ws.Column(3).Width = 21;
        ws.Column(4).Width = 13;
        ws.Column(5).Width = 17;
        ws.Column(6).Width = 15;
        ws.Column(7).Width = 13;
        ws.Column(8).Width = 13;

        var lastRow = Math.Max(PicklistFirstDataRow, PicklistFirstDataRow + dataRowCount - 1);
        var borderedRange = ws.Range(2, 1, lastRow, 8);
        borderedRange.Style.Font.FontName = "Arial";
        borderedRange.Style.Font.FontSize = 10;
        borderedRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        borderedRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        borderedRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        borderedRange.Style.Border.OutsideBorderColor = XLColor.Black;
        borderedRange.Style.Border.InsideBorderColor = XLColor.Black;

        ws.Range("A2:H2").Merge();
        ws.Cell("A2").Value = "GODREJ CONSUMER PRODUCTS LTD";
        ws.Range("A3:H3").Merge();
        ws.Cell("A3").Value = string.IsNullOrWhiteSpace(header.WarehouseAddress) ? "NA" : header.WarehouseAddress;
        ws.Range("A4:H4").Merge();
        ws.Cell("A4").Value = "Picklist";

        ws.Range("A2:H4").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        ws.Range("A2:H4").Style.Font.Bold = true;
        ws.Cell("A4").Style.Font.FontSize = 15;

        void Label(string cell, string text)
        {
            ws.Cell(cell).Value = text;
            ws.Cell(cell).Style.Font.Bold = true;
        }

        ws.Range("B5:C5").Merge();
        ws.Range("B6:C6").Merge();
        ws.Range("B7:C7").Merge();
        ws.Range("B8:C8").Merge();
        ws.Range("G5:H5").Merge();
        ws.Range("G6:H6").Merge();
        ws.Range("G7:H7").Merge();
        ws.Range("G8:H8").Merge();

        Label("A5", "Transport");
        Label("D5", "GATE NO:");
        Label("F5", "Plan Time:");
        Label("A6", "Vehicle no");
        Label("F6", "Date");
        Label("A7", "Destination");
        Label("F7", "Start Time");
        Label("A8", "Driver No");
        Label("F8", "End Time");

        var fields = header.Fields;
        void SetText(string cell, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) ws.Cell(cell).Value = value;
        }

        SetText("B5", fields?.TransportName);
        SetText("E5", fields?.GateNumber);
        SetText("G5", fields?.PlanTime);
        SetText("B6", fields?.VehicleNumber);
        if (!string.IsNullOrWhiteSpace(fields?.DateText))
        {
            ws.Cell("G6").Value = fields.DateText;
        }
        else
        {
            ws.Cell("G6").Value = header.CreatedAt.ToString("dd.MM.yyyy");
        }
        SetText("B7", header.PlantName);
        SetText("G7", fields?.StartTime);
        SetText("B8", fields?.DriverNumber);
        SetText("G8", fields?.EndTime);

        string[] columnHeaders =
            ["Material Code", "Material Desc.", "Total Stock in CFB", "Mfg Month", "Pallet Position", "Plant Name"];
        for (var column = 0; column < columnHeaders.Length; column++)
        {
            ws.Cell(10, column + 1).Value = columnHeaders[column];
        }

        ws.Range("A10:H10").Style.Font.Bold = true;
        ws.Range("A10:H10").Style.Fill.BackgroundColor = XLColor.FromHtml("#F3F4F6");
        ws.Range("A10:H10").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;

        ws.Row(1).Height = 10;
        ws.Row(2).Height = 22;
        ws.Row(3).Height = 22;
        ws.Row(4).Height = 30;
        for (var row = 5; row <= 10; row++) ws.Row(row).Height = 22;
        for (var row = PicklistFirstDataRow; row <= lastRow; row++) ws.Row(row).Height = 22;

        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.CenterHorizontally = true;
        ws.PageSetup.SetRowsToRepeatAtTop(2, 8);
        ws.PageSetup.Margins.Top = 0.25;
        ws.PageSetup.Margins.Bottom = 0.25;
        ws.PageSetup.Margins.Left = 0.25;
        ws.PageSetup.Margins.Right = 0.25;
    }

    private static string DescribeAvailability(AllocationStatus status) => status switch
    {
        AllocationStatus.Fulfilled => "Available",
        AllocationStatus.Partial => "Partial Available",
        _ => "Not available"
    };

    private const int LoadingSheetFirstDataRow = 12;

    /// <summary>Reproduces the GCPL Loading Sheet's exact static design (merges, borders, fonts,
    /// column widths, section labels) - everything except the data table rows, which the caller
    /// fills in separately via <see cref="WriteLoadingSheetDataRow"/> since the row count varies
    /// per pullout. <paramref name="fields"/> carries through whatever was captured from the
    /// original upload (Transport, Vehicle no, Driver No, Gate No, Plan/Start/End Time, Weight,
    /// Volume); when null (no upload, e.g. the blank sample template), those labels are reproduced
    /// but left blank for manual fill-in. <paramref name="address"/> comes from the pullout's
    /// Warehouse master Address field - "NA" when that warehouse has none set.</summary>
    private static void BuildLoadingSheetLayout(IXLWorksheet ws, string? indent, DateTimeOffset? date, string? destination, PulloutLoadingSheetFieldsDto? fields, string? address = null, int dataRowCount = 0)
    {
        ws.Column(1).Width = 15;
        ws.Column(2).Width = 65;
        ws.Column(3).Width = 11;
        ws.Column(4).Width = 11;
        ws.Column(5).Width = 11;
        ws.Column(6).Width = 11;
        ws.Column(7).Width = 12;
        ws.Column(8).Width = 21;

        // The footer (Driver Sign / Loading Total / Sr.No table / Total) always sat at fixed rows
        // 35-43, which only left room for 23 data rows (12-34) before it started overwriting the
        // footer's own cells - this pushes the footer below however many data rows this pullout
        // actually has, while keeping the original 35-43 layout/spacing for the common case.
        var footerStartRow = Math.Max(35, LoadingSheetFirstDataRow + dataRowCount + 1);
        var lastRow = footerStartRow + 8;

        var whole = ws.Range(1, 1, lastRow, 8);
        whole.Style.Font.FontName = "Arial";
        whole.Style.Font.FontSize = 10;
        whole.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        whole.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        whole.Style.Border.OutsideBorderColor = XLColor.FromHtml("#222222");
        whole.Style.Border.InsideBorderColor = XLColor.FromHtml("#222222");
        whole.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        ws.Row(1).Height = 21;
        ws.Row(2).Height = 23;
        ws.Row(3).Height = 23;
        ws.Row(4).Height = 30;
        for (var r = 5; r <= 11; r++) ws.Row(r).Height = 21;

        ws.Range("A1:H1").Merge();

        ws.Range("A2:H2").Merge();
        ws.Cell(2, 1).Value = "GODREJ CONSUMER PRODUCTS LTD";
        ws.Cell(2, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        ws.Range("A3:H3").Merge();
        ws.Cell(3, 1).Value = string.IsNullOrWhiteSpace(address) ? "NA" : address;
        ws.Cell(3, 1).Style.Font.Bold = true;
        ws.Cell(3, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        ws.Range("A4:H4").Merge();
        ws.Cell(4, 1).Value = "Loading Sheet";
        ws.Cell(4, 1).Style.Font.Bold = true;
        ws.Cell(4, 1).Style.Font.FontSize = 15;
        ws.Cell(4, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        void Label(int row, int col, string text)
        {
            ws.Cell(row, col).Value = text;
            ws.Cell(row, col).Style.Font.Bold = true;
        }

        Label(5, 1, "Transport");
        ws.Range("B5:C5").Merge();
        if (fields?.TransportName is not null) ws.Cell(5, 2).Value = fields.TransportName;
        Label(5, 4, "GATE NO:");
        Label(5, 6, "Plan Time:");
        if (fields?.PlanTime is not null) ws.Cell(5, 7).Value = fields.PlanTime;
        if (fields?.WeightText is not null) ws.Cell(5, 8).Value = fields.WeightText;

        Label(6, 1, "Vehicle no");
        ws.Range("B6:C6").Merge();
        if (fields?.VehicleNumber is not null) ws.Cell(6, 2).Value = fields.VehicleNumber;
        if (fields?.GateNumber is not null) ws.Cell(6, 4).Value = fields.GateNumber;
        Label(6, 6, "Date");
        if (fields?.DateText is not null)
        {
            ws.Cell(6, 7).Value = fields.DateText;
        }
        else if (date is not null)
        {
            ws.Cell(6, 7).Value = date.Value.ToString("dd.MM.yyyy");
        }
        if (fields?.VolumeText is not null) ws.Cell(6, 8).Value = fields.VolumeText;

        Label(7, 1, "Destination");
        ws.Range("B7:C7").Merge();
        if (destination is not null)
        {
            ws.Cell(7, 2).Value = destination;
        }
        Label(7, 6, "Start Time");
        if (fields?.StartTime is not null) ws.Cell(7, 7).Value = fields.StartTime;

        Label(8, 1, "Driver No");
        ws.Range("B8:C8").Merge();
        if (fields?.DriverNumber is not null) ws.Cell(8, 2).Value = fields.DriverNumber;
        Label(8, 6, "End Time");
        if (fields?.EndTime is not null) ws.Cell(8, 7).Value = fields.EndTime;

        ws.Range("B9:C9").Merge();

        ws.Range("G10:H10").Merge();
        ws.Cell(10, 6).Value = "Indent";
        if (indent is not null)
        {
            ws.Cell(10, 7).Value = indent;
        }

        string[] columnHeaders = ["Code", "Description", "Del Qty", "Priority", "MRP", "PKD", "Load Qty", "Remarks"];
        for (var c = 0; c < columnHeaders.Length; c++)
        {
            Label(11, c + 1, columnHeaders[c]);
        }

        WriteLoadingSheetFooter(ws, footerStartRow);

        // Ready to print: A4 landscape, one page wide, the column header row repeated on every page.
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.CenterHorizontally = true;
        ws.PageSetup.Margins.Left = ws.PageSetup.Margins.Right = 0.25;
        ws.PageSetup.Margins.Top = ws.PageSetup.Margins.Bottom = 0.25;
        ws.PageSetup.SetRowsToRepeatAtTop(11, 11);
    }

    /// <summary>The GCPL Loading Sheet's standard 9-row footer (Driver Sign / Loading Total,
    /// Supervisor Sign / Checked By, blank, Sr.No/Delivery No/Del Qty/Total Spending header, 3
    /// numbered rows, Total), starting at <paramref name="footerStartRow"/>. Shared by every
    /// Loading Sheet layout this service writes, so the footer looks identical everywhere.</summary>
    private static void WriteLoadingSheetFooter(IXLWorksheet ws, int footerStartRow)
    {
        void Label(int row, int col, string text)
        {
            ws.Cell(row, col).Value = text;
            ws.Cell(row, col).Style.Font.Bold = true;
        }

        ws.Row(footerStartRow).Height = 21;

        var driverSignRow = footerStartRow + 1;
        ws.Range(driverSignRow, 1, driverSignRow, 2).Merge();
        ws.Cell(driverSignRow, 1).Value = "Driver Sign";
        ws.Cell(driverSignRow, 3).Value = "Loading Total";
        ws.Row(driverSignRow).Height = 21;

        var supervisorSignRow = footerStartRow + 2;
        ws.Range(supervisorSignRow, 1, supervisorSignRow, 2).Merge();
        ws.Cell(supervisorSignRow, 1).Value = "Supervisor Sign";
        ws.Cell(supervisorSignRow, 3).Value = "Checked By";
        ws.Row(supervisorSignRow).Height = 21;

        ws.Row(footerStartRow + 3).Height = 21;

        var deliveryHeaderRow = footerStartRow + 4;
        Label(deliveryHeaderRow, 1, "Sr.No.");
        Label(deliveryHeaderRow, 2, "Delivery No");
        Label(deliveryHeaderRow, 3, "Del Qty");
        Label(deliveryHeaderRow, 4, "Total Spending");
        ws.Row(deliveryHeaderRow).Height = 21;

        for (var i = 0; i < 3; i++)
        {
            var row = deliveryHeaderRow + 1 + i;
            ws.Cell(row, 1).Value = i + 1;
            ws.Row(row).Height = 21;
        }

        var totalRow = deliveryHeaderRow + 4;
        ws.Range(totalRow, 1, totalRow, 2).Merge();
        ws.Cell(totalRow, 1).Value = "Total";
        ws.Row(totalRow).Height = 21;
    }

    private static void WriteLoadingSheetDataRow(IXLWorksheet ws, int row, long code, string description, decimal delQty, string? priority, string? remarks)
    {
        ws.Row(row).Height = 20;
        ws.Cell(row, 1).Value = code.ToString();
        ws.Cell(row, 1).Style.NumberFormat.Format = "@";
        ws.Cell(row, 2).Value = description;
        ws.Cell(row, 3).Value = delQty;
        ws.Cell(row, 3).Style.NumberFormat.Format = "0";
        if (priority is not null)
        {
            ws.Cell(row, 4).Value = priority;
        }
        if (remarks is not null)
        {
            ws.Cell(row, 8).Value = remarks;
        }
    }

    /// <summary>Scans rows 1..maxRow, every column, for a cell whose text equals <paramref name="label"/>
    /// exactly, and returns the next column's text on that same row (trimmed), or null if not
    /// found/blank. Covers both the left label column (Transport, Vehicle no, ...) and the right
    /// one (Plan Time:, Date, Start Time, End Time), since both sit one column left of their value.</summary>
    private static string? FindLabeledValue(IXLWorksheet ws, int maxRow, string label)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            for (var col = 1; col <= 7; col++)
            {
                if (ws.Cell(row, col).GetString().Trim().Equals(label, StringComparison.OrdinalIgnoreCase))
                {
                    return NullIfEmpty(ws.Cell(row, col + 1).GetString());
                }
            }
        }

        return null;
    }

    /// <summary>Scans rows 1..maxRow, every column, for a cell whose text contains
    /// <paramref name="labelContains"/>, and returns the text one row below in that same column
    /// (trimmed), or null if not found/blank. The Loading Sheet's "GATE NO:" label sits one row
    /// above its value, unlike every other header label.</summary>
    private static string? FindLabeledValueBelow(IXLWorksheet ws, int maxRow, string labelContains)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            for (var col = 1; col <= 8; col++)
            {
                if (ws.Cell(row, col).GetString().Contains(labelContains, StringComparison.OrdinalIgnoreCase))
                {
                    return NullIfEmpty(ws.Cell(row + 1, col).GetString());
                }
            }
        }

        return null;
    }

    /// <summary>Like <see cref="FindLabeledValueBelow"/>, but only for "Indent", and only ever
    /// reads a row strictly before <paramref name="headerRow"/> (the "Code" column-header row) as
    /// the value - unlike GATE NO, an "Indent" label can sit immediately above that header row with
    /// no gap, and the generic version would then read the header row's own cell (e.g. "PKD") as if
    /// it were the indent value.</summary>
    private static string? FindIndentValueBelowLabel(IXLWorksheet ws, int headerRow)
    {
        for (var row = 1; row < headerRow; row++)
        {
            for (var col = 1; col <= 8; col++)
            {
                if (ws.Cell(row, col).GetString().Contains("Indent", StringComparison.OrdinalIgnoreCase))
                {
                    var valueRow = row + 1;
                    return valueRow < headerRow ? NullIfEmpty(ws.Cell(valueRow, col).GetString()) : null;
                }
            }
        }

        return null;
    }

    /// <summary>Scans rows 1..maxRow, every column, for a cell whose text starts with
    /// <paramref name="prefix"/> and returns that whole cell's text verbatim - Weight/Volume are a
    /// single combined label+value cell on the Loading Sheet (e.g. "Weight 35MT"), not a separate
    /// label/value pair.</summary>
    private static string? FindTextStartingWith(IXLWorksheet ws, int maxRow, string prefix)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            for (var col = 1; col <= 8; col++)
            {
                var text = ws.Cell(row, col).GetString().Trim();
                if (text.Length > 0 && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }
            }
        }

        return null;
    }

    public byte[] WriteStockMaster(IReadOnlyList<StockMasterRowDto> rows)
    {
        string[] headers = ["Material Code", "Material Desc.", "Design Type", "Velocity", "Season", "Active", "Total Stock in CFB", "Mfg Month", "Pallet Position", "Stock Type", "Stock Status"];

        return WriteRows("Inventory Master", headers, rows, (ws, r, i) =>
        {
            ws.Cell(r, 1).Value = i.MaterialNumber;
            ws.Cell(r, 2).Value = i.MaterialDescription;
            ws.Cell(r, 3).Value = i.DesignType;
            ws.Cell(r, 4).Value = i.MovementTypeCode;
            ws.Cell(r, 5).Value = i.SeasonCode;
            ws.Cell(r, 6).Value = i.IsActive ? "Active" : "Inactive";
            ws.Cell(r, 7).Value = i.QuantityBoxes;
            ws.Cell(r, 8).Value = i.MfgMonthLabel;
            ws.Cell(r, 9).Value = i.PalletPositionCode;
            ws.Cell(r, 10).Value = i.StockSubtypeName;
            ws.Cell(r, 11).Value = i.StockStatus;
        });
    }

    public IReadOnlyList<StockMasterImportRow> ReadStockMaster(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();

        var headerRow = FindHeaderRow(ws, "Material Code");
        var rows = new List<StockMasterImportRow>();

        var row = headerRow + 1;
        while (true)
        {
            var cellA = ws.Cell(row, 1);
            // The sheet ends at the first completely blank row. A row with a Material Code that is not a number (e.g.
            // "40034354x") is kept and reported by the import instead of silently ending the data there.
            if (cellA.IsEmpty() && ws.Cell(row, 3).IsEmpty() && ws.Cell(row, 4).IsEmpty() && ws.Cell(row, 5).IsEmpty())
            {
                break;
            }

            long materialNumber = 0;
            var validCode = !cellA.IsEmpty() && cellA.TryGetValue(out materialNumber) && materialNumber > 0;
            rows.Add(new StockMasterImportRow(
                MaterialNumber: validCode ? materialNumber : 0,
                QuantityBoxes: ReadDecimal(ws.Cell(row, 3)),
                MfgMonthText: ws.Cell(row, 4).GetString().Trim(),
                PalletPositionCode: ws.Cell(row, 5).GetString().Trim(),
                RowNumber: row,
                InvalidMaterialCode: validCode ? null : cellA.GetString().Trim()));

            row++;
        }

        return rows;
    }

    public byte[] WriteStockMasterTemplate()
    {
        string[] headers = ["Material Code", "Active", "Total Stock in CFB", "Mfg Month", "Pallet Position"];

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Inventory Master");
        WriteHeader(ws, headers);

        var samples = new object[][]
        {
            [40034354, "Active", 40, "MAR|2026", "A-01-01"],
            [40058047, "Active", 80, "MAR|2026", "A-01-02"],
            [40063045, "Active", 25, "JUN|2026", "B-02-01"]
        };

        for (var r = 0; r < samples.Length; r++)
        {
            for (var c = 0; c < samples[r].Length; c++)
            {
                ws.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(samples[r][c]);
            }
        }

        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] WriteInwardDownload(IReadOnlyList<InwardDownloadRow> rows)
    {
        var first = rows.FirstOrDefault();
        return WriteInwardDownload(new InwardDownloadDto(
            rows,
            new InwardDownloadHeaderDto(first?.ReferenceNumber ?? string.Empty, first?.VehicleNumber, first?.LrNumber, null),
            []));
    }

    /// <summary>Two sheets, like the Pullout download: "Inward Download" (the allocation rows, editable and
    /// re-uploadable for location reassignment) and "Unloading Sheet" (the uploaded lines with a remark on
    /// whether each was fully, partly or not allocated). Both repeat the first seven rows of the original
    /// upload at the top when the GRN came from an upload. There is no GRN Reference column: the GRN number is on
    /// the Unloading Sheet and in the file name, and <see cref="ReadInwardPutawayReassignment"/> ties each row to its
    /// GRN through the hidden Put-away ID (column 10) instead.</summary>
    public byte[] WriteInwardDownload(InwardDownloadDto download)
    {
        string[] headers =
        [
            "Material Code", "Material Desc.", "Mfg Month", "Requested (CFB)", "Allocated (CFB)",
            "Line Status", "Pallet Position", "Qty at Position (CFB)", "Put-away Status",
            "Put-away ID", "Vehicle No.", "LR No."
        ];

        var block = InwardUploadHeaderBlock.TryParse(download.Header.UploadHeaderJson);

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Inward Download");

        // The reassignment reader finds the table by scanning the first ten rows for "GRN Reference", so
        // seven copied rows plus one blank row (table header on row 9) keeps that round-trip working.
        var headerRow = 1;
        if (block is not null)
        {
            // This sheet is the put-away plan, so the client's "UNLOADING SHEET" title becomes "PUTAWAY SHEET";
            // the Unloading Sheet itself keeps the client's original wording.
            WriteUploadHeaderBlock(ws, block, renameUnloadingTitleTo: "PUTAWAY SHEET");
            headerRow = InwardUploadHeaderBlock.RowCount + 2;
        }

        for (var c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(headerRow, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        var rowNum = headerRow + 1;
        foreach (var item in download.Rows)
        {
            ws.Cell(rowNum, 1).Value = item.MaterialNumber;
            ws.Cell(rowNum, 2).Value = item.MaterialDescription;
            ws.Cell(rowNum, 3).Value = item.MfgMonthLabel;
            ws.Cell(rowNum, 4).Value = item.RequestedQuantityBoxes;
            ws.Cell(rowNum, 5).Value = item.AllocatedQuantityBoxes;
            ws.Cell(rowNum, 6).Value = item.LineStatus;
            ws.Cell(rowNum, 7).Value = item.LocationCode;
            ws.Cell(rowNum, 8).Value = item.QuantityBoxes;
            ws.Cell(rowNum, 9).Value = item.PutawayStatus;
            ws.Cell(rowNum, 10).Value = XLCellValue.FromObject(item.PutawayId);
            ws.Cell(rowNum, 11).Value = item.VehicleNumber ?? string.Empty;
            ws.Cell(rowNum, 12).Value = item.LrNumber ?? string.Empty;
            ws.Cell(rowNum, 11).Style.NumberFormat.Format = "@";
            ws.Cell(rowNum, 12).Style.NumberFormat.Format = "@";
            var editableFill = item.PutawayStatus.Equals("Reserved", StringComparison.OrdinalIgnoreCase)
                ? XLColor.FromHtml("#EAF2FF")
                : XLColor.FromHtml("#F1F5F9");
            ws.Cell(rowNum, 7).Style.Fill.BackgroundColor = editableFill;
            ws.Cell(rowNum, 8).Style.Fill.BackgroundColor = editableFill;
            rowNum++;
        }

        ws.SheetView.FreezeRows(headerRow);
        ws.Range(headerRow, 1, Math.Max(rowNum - 1, headerRow), headers.Length).SetAutoFilter();
        ws.Column(10).Hide();
        ws.Columns().AdjustToContents(headerRow);

        // Ready to print: A4 landscape, one page wide, table header repeated on every page. The put-away sheet prints without the hidden
        // Put-away ID and without the Vehicle No. / LR No. columns (the print area stops at Put-away Status).
        ApplyPrintSetup(ws, headerRow, lastPrintColumn: 9, lastRow: Math.Max(rowNum - 1, headerRow), download.Header.ReferenceNumber);

        if (download.UnloadingRows.Count > 0)
        {
            WriteUnloadingSheet(workbook, download, block);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>The upload's first seven rows, cell for cell, with its merged ranges and a plain bordered
    /// look; labels (anything ending in ":" or ":-", or written in capitals) are bold and the title row is
    /// centred, as on the client's own sheet.</summary>
    private static void WriteUploadHeaderBlock(IXLWorksheet ws, InwardUploadHeaderBlock block, string? renameUnloadingTitleTo = null)
    {
        var lastColumn = Math.Max(block.Rows.Max(r => r.Count), 1);
        for (var r = 0; r < block.Rows.Count && r < InwardUploadHeaderBlock.RowCount; r++)
        {
            for (var c = 0; c < block.Rows[r].Count; c++)
            {
                var text = block.Rows[r][c];
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                if (renameUnloadingTitleTo is not null && text.Trim().Equals("UNLOADING SHEET", StringComparison.OrdinalIgnoreCase))
                {
                    text = renameUnloadingTitleTo;
                }

                var cell = ws.Cell(r + 1, c + 1);
                cell.Value = text;
                cell.Style.NumberFormat.Format = "@";
                var isLabel = text.EndsWith(':') || text.EndsWith(":-") || (text.Any(char.IsLetter) && text == text.ToUpperInvariant());
                cell.Style.Font.Bold = isLabel;
            }
        }

        foreach (var merged in block.MergedRanges)
        {
            try
            {
                ws.Range(merged).Merge();
            }
            catch (ArgumentException)
            {
                // A merged range that no longer parses is cosmetic only - skip it, keep the values.
            }
        }

        var title = ws.Cell(1, 1);
        title.Style.Font.FontSize = 14;
        title.Style.Font.Bold = true;
        title.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        var area = ws.Range(1, 1, InwardUploadHeaderBlock.RowCount, lastColumn);
        area.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        area.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
    }

    private static void WriteUnloadingSheet(XLWorkbook workbook, InwardDownloadDto download, InwardUploadHeaderBlock? block)
    {
        var ws = workbook.Worksheets.Add("Unloading Sheet");
        const int tableHeaderRow = InwardUploadHeaderBlock.RowCount + 1;
        const int columnCount = 7;

        if (block is not null)
        {
            WriteUploadHeaderBlock(ws, block);
        }
        else
        {
            // Manual entry or a single-sheet upload has no original header to repeat, so write a minimal
            // one at the client's own cell positions (LR No at D2, Vehicle No at D3).
            ws.Cell(1, 1).Value = "UNLOADING SHEET";
            ws.Range(1, 1, 1, 6).Merge();
            ws.Cell(2, 3).Value = "LR NO :-";
            ws.Cell(2, 4).Value = download.Header.LrNumber ?? string.Empty;
            ws.Cell(3, 3).Value = "Vehicle No:-";
            ws.Cell(3, 4).Value = download.Header.VehicleNumber ?? string.Empty;
            ws.Cell(2, 3).Style.Font.Bold = true;
            ws.Cell(3, 3).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            var area = ws.Range(1, 1, InwardUploadHeaderBlock.RowCount, 6);
            area.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            area.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        }

        // The system's GRN number sits beside the copied block (outside the client's A-F columns).
        var referenceColumn = Math.Max(8, (block?.Rows.Max(r => r.Count) ?? 6) + 2);
        ws.Cell(1, referenceColumn).Value = "GRN Reference";
        ws.Cell(1, referenceColumn).Style.Font.Bold = true;
        ws.Cell(2, referenceColumn).Value = download.Header.ReferenceNumber;

        string[] headers = ["Code", "Desc", "Qty", "Inbound Delv No", "Physical Qty", "Pkd/Batch", "Remarks"];
        for (var c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(tableHeaderRow, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        }

        var row = tableHeaderRow + 1;
        foreach (var line in download.UnloadingRows)
        {
            ws.Cell(row, 1).Value = line.Code;
            ws.Cell(row, 1).Style.NumberFormat.Format = "@";
            ws.Cell(row, 2).Value = line.MaterialDescription;
            ws.Cell(row, 3).Value = line.RequestedQuantityBoxes;
            ws.Cell(row, 3).Style.NumberFormat.Format = "0";
            ws.Cell(row, 6).Value = line.MfgMonthLabel;
            ws.Cell(row, 7).Value = line.Remarks;
            ws.Cell(row, 7).Style.Fill.BackgroundColor = line.Remarks switch
            {
                "Fully allocated" => XLColor.FromHtml("#DCFCE7"),
                "Partially allocated" => XLColor.FromHtml("#FEF3C7"),
                _ => XLColor.FromHtml("#FEE2E2")
            };
            row++;
        }

        var table = ws.Range(tableHeaderRow, 1, row - 1, columnCount);
        table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

        ws.Column(1).Width = 14;
        ws.Column(2).Width = 52;
        ws.Column(3).Width = 10;
        ws.Column(4).Width = 18;
        ws.Column(5).Width = 14;
        ws.Column(6).Width = 14;
        ws.Column(7).Width = 22;
        ws.Column(referenceColumn).AdjustToContents();

        // The GRN reference sits outside the client's columns; keep it off the printout (it is in the page footer).
        ApplyPrintSetup(ws, tableHeaderRow, lastPrintColumn: columnCount, lastRow: Math.Max(row - 1, tableHeaderRow), download.Header.ReferenceNumber);
    }

    /// <summary>A4 landscape, fitted to one page wide (as many pages tall as needed), narrow margins, centred, the table header row repeated on each
    /// page, and a footer with the GRN reference and the page number - so the sheet can be printed straight from Excel without formatting first.</summary>
    private static void ApplyPrintSetup(IXLWorksheet ws, int headerRow, int lastPrintColumn, int lastRow, string referenceNumber)
    {
        var setup = ws.PageSetup;
        setup.PaperSize = XLPaperSize.A4Paper;
        setup.PageOrientation = XLPageOrientation.Landscape;
        setup.FitToPages(1, 0);
        setup.Margins.Left = setup.Margins.Right = 0.4;
        setup.Margins.Top = setup.Margins.Bottom = 0.5;
        setup.CenterHorizontally = true;
        setup.PrintAreas.Clear();
        setup.PrintAreas.Add(1, 1, lastRow, lastPrintColumn);
        setup.SetRowsToRepeatAtTop(headerRow, headerRow);
        setup.Footer.Left.AddText(referenceNumber, XLHFOccurrence.AllPages);
        setup.Footer.Right.AddText("Page ", XLHFOccurrence.AllPages);
        setup.Footer.Right.AddText(XLHFPredefinedText.PageNumber, XLHFOccurrence.AllPages);
        setup.Footer.Right.AddText(" of ", XLHFOccurrence.AllPages);
        setup.Footer.Right.AddText(XLHFPredefinedText.NumberOfPages, XLHFOccurrence.AllPages);
    }

    /// <summary>Reads a GRN's Inward Download sheet back for location reassignment. Understands both layouts: the
    /// current one (starts at "Material Code", Put-away ID in column 10) and the earlier one that began with a
    /// "GRN Reference" column (everything one column to the right, Put-away ID in column 11), so a file downloaded
    /// before that column was removed still uploads. Rows above the table (the repeated upload header) are skipped.</summary>
    public IReadOnlyList<InwardPutawayReassignmentImportRow> ReadInwardPutawayReassignment(Stream fileStream)
    {
        using var workbook = LoadWorkbook(fileStream);
        var ws = workbook.Worksheets.First();

        int? headerRow = null;
        var legacyLayout = false;
        for (var row = 1; row <= 10 && headerRow is null; row++)
        {
            var text = ws.Cell(row, 1).GetString();
            if (text.Contains("GRN Reference", StringComparison.OrdinalIgnoreCase))
            {
                headerRow = row;
                legacyLayout = true;
            }
            else if (text.Contains("Material Code", StringComparison.OrdinalIgnoreCase))
            {
                headerRow = row;
            }
        }

        if (headerRow is null)
        {
            throw new InvalidOperationException(
                "This workbook is not a GRN allocation download. Download the GRN Excel again, edit only Pallet Position and Qty at Position, and re-upload it.");
        }

        var shift = legacyLayout ? 1 : 0;
        int Col(int currentLayoutColumn) => currentLayoutColumn + shift;

        if (!ws.Cell(headerRow.Value, Col(10)).GetString().Trim().Equals("Put-away ID", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "This workbook does not contain put-away identifiers. Download the GRN Excel again, edit only Pallet Position and Qty at Position, and re-upload it.");
        }

        var rows = new List<InwardPutawayReassignmentImportRow>();
        for (var row = headerRow.Value + 1; ; row++)
        {
            // The first column (GRN Reference in the old layout, Material Code in the current one) ends the table when blank.
            if (string.IsNullOrWhiteSpace(ws.Cell(row, 1).GetString()))
            {
                break;
            }

            var reference = legacyLayout ? ws.Cell(row, 1).GetString().Trim() : null;

            if (!ws.Cell(row, Col(1)).TryGetValue(out long materialNumber) || materialNumber <= 0)
            {
                throw new InvalidOperationException($"Row {row}: Material Code is missing or invalid.");
            }

            var putawayId = ws.Cell(row, Col(10)).TryGetValue(out int parsedId) && parsedId > 0
                ? parsedId
                : (int?)null;

            rows.Add(new InwardPutawayReassignmentImportRow(
                reference,
                materialNumber,
                ws.Cell(row, Col(3)).GetString().Trim(),
                ReadDecimal(ws.Cell(row, Col(4))),
                ReadDecimal(ws.Cell(row, Col(5))),
                ws.Cell(row, Col(7)).GetString().Trim(),
                ReadDecimal(ws.Cell(row, Col(8))),
                ws.Cell(row, Col(9)).GetString().Trim(),
                putawayId,
                row));
        }

        if (rows.Count == 0)
        {
            throw new InvalidOperationException("The workbook does not contain any GRN allocation rows.");
        }

        return rows;
    }

    private static byte[] WriteRows<T>(
        string sheetName,
        string[] headers,
        IReadOnlyList<T> rows,
        Action<IXLWorksheet, int, T> writeRow)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add(sheetName);

        for (var c = 0; c < headers.Length; c++)
        {
            ws.Cell(1, c + 1).Value = headers[c];
            ws.Cell(1, c + 1).Style.Font.Bold = true;
        }

        var rowNum = 2;
        foreach (var item in rows)
        {
            writeRow(ws, rowNum, item);
            rowNum++;
        }

        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteHeader(IXLWorksheet ws, string[] headers)
    {
        for (var c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }
    }

    /// <summary>
    /// Opening a workbook can throw exceptions from deep inside ClosedXML's OpenXML parser -
    /// including a raw <see cref="NullReferenceException"/> on files it can't fully handle (a
    /// corrupted download, a .xls file renamed to .xlsx, one saved by software ClosedXML doesn't
    /// support). Every upload page's Razor catch surfaces ex.Message directly to the user, so
    /// leaving that uncaught would show "Object reference not set to an instance of an object."
    /// instead of something actionable.
    /// </summary>
    private static XLWorkbook LoadWorkbook(Stream fileStream)
    {
        try
        {
            return new XLWorkbook(fileStream);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException(
                "Unable to read this Excel file. Make sure it's a valid, unmodified .xlsx file - " +
                "not .xls, not a renamed or corrupted file. Downloading and using the Sample Format " +
                "template usually resolves this.", ex);
        }
    }

    private static int FindHeaderRow(IXLWorksheet ws, string firstColumnLabelContains, int maxRow = 10)
    {
        for (var row = 1; row <= maxRow; row++)
        {
            var text = ws.Cell(row, 1).GetString();
            if (text.Contains(firstColumnLabelContains, StringComparison.OrdinalIgnoreCase))
            {
                return row;
            }
        }

        // Fall back to row 1 (a plain data-only upload with no header row).
        return 1;
    }

    private static int? FindHeaderColumn(IXLWorksheet ws, int headerRow, string header)
    {
        var lastColumn = ws.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 0;
        for (var col = 1; col <= lastColumn; col++)
        {
            if (ws.Cell(headerRow, col).GetString().Trim().Equals(header, StringComparison.OrdinalIgnoreCase))
            {
                return col;
            }
        }
        return null;
    }

    /// <summary>Reads a Pkd/Batch cell that may be a real Excel date (shown as "Sep-26", value
    /// 01/09/2026) or text, returning the "MMM|yyyy" label MfgMonthParser expects.</summary>
    private static string? ReadMfgMonthText(IXLCell cell)
    {
        if (cell.DataType == XLDataType.DateTime)
        {
            var date = cell.GetDateTime();
            return $"{date:MMM}|{date:yyyy}".ToUpperInvariant();
        }
        if (cell.DataType == XLDataType.Number && cell.Value.GetNumber() is var serial and > 20000 and < 80000)
        {
            var date = DateTime.FromOADate(serial);
            return $"{date:MMM}|{date:yyyy}".ToUpperInvariant();
        }
        if (cell.HasFormula && !cell.IsEmpty() && cell.TryGetValue<DateTime>(out var formulaDate))
        {
            return $"{formulaDate:MMM}|{formulaDate:yyyy}".ToUpperInvariant();
        }
        return NullIfEmpty(cell.GetString());
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string ParseSeasonCode(string text)
    {
        var normalized = text.Trim();
        return normalized switch
        {
            _ when normalized.Equals(SeasonCodes.Summer, StringComparison.OrdinalIgnoreCase) => SeasonCodes.Summer,
            _ when normalized.Equals(SeasonCodes.Winter, StringComparison.OrdinalIgnoreCase) => SeasonCodes.Winter,
            _ => SeasonCodes.Rainy
        };
    }

    private static int ReadInt(IXLCell cell, int fallback) =>
        cell.TryGetValue(out int value) ? value : fallback;

    // A blank/non-numeric cell's .GetValue<double>() throws InvalidCastException, which used to
    // propagate all the way out of the reader before any row could be validated or reported as an
    // error - crashing the whole import with a cryptic "Cannot convert ...'s value to
    // System.Double" message instead of a clean per-row validation error. TryGetValue instead
    // degrades to 0, which the importer's own required-field checks then catch and report normally.
    private static decimal ReadDecimal(IXLCell cell) =>
        cell.TryGetValue(out double value) ? (decimal)value : 0m;

    private static bool ParseActive(string text)
    {
        var normalized = text.Trim();
        return normalized.Equals("Active", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Yes", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("True", StringComparison.OrdinalIgnoreCase)
            || normalized == "1";
    }

    private static string ParseMovementTypeCode(string text)
    {
        var normalized = text.Trim().Replace("-", string.Empty).Replace(" ", string.Empty);
        return normalized.Equals(SkuMovementTypeCodes.FastMoving, StringComparison.OrdinalIgnoreCase)
            ? SkuMovementTypeCodes.FastMoving
            : SkuMovementTypeCodes.SlowMoving;
    }

    private static string ParseZoneTypeCode(string text)
    {
        var normalized = text.Trim().Replace("-", string.Empty).Replace(" ", string.Empty);
        return normalized switch
        {
            _ when normalized.Equals(ZoneTypeCodes.Fast, StringComparison.OrdinalIgnoreCase) => ZoneTypeCodes.Fast,
            _ when normalized.Equals(ZoneTypeCodes.Seasonal, StringComparison.OrdinalIgnoreCase) => ZoneTypeCodes.Seasonal,
            _ when normalized.Equals(ZoneTypeCodes.DispatchNear, StringComparison.OrdinalIgnoreCase) => ZoneTypeCodes.DispatchNear,
            _ => ZoneTypeCodes.Reserve
        };
    }
}
