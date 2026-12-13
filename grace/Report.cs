/*
 * Copyright (c) 2023 White Acre Software LLC
 * All rights reserved.
 *
 * This software is the confidential and proprietary information
 * of White Acre Software LLC. You shall not disclose such
 * Confidential Information and shall use it only in accordance
 * with the terms of the license agreement you entered into with
 * White Acre Software LLC.
 *
 * Year: 2023
 */
using grace.data.models;
using NLog;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using System.Data;
using System.IO;


namespace grace
{
    // DataTable holds no unmanaged resources and is handed out to callers, so it is not disposed here.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
        Justification = "DataTable does not need disposal")]
    public class Report
    {
        private int currentRow;
        public ExcelPackage package { get; }
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        private int endLastBlock;
        private int currentPage;
        private DataTable dataTable;

        // Cached data for bulk operations - avoids N+1 queries
        private Dictionary<int, Total>? cachedTotals;
        private Dictionary<int, List<CollectionName>>? cachedCollections;

        public Report()
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
            this.package = new ExcelPackage();
            this.dataTable = new DataTable();

            // Define columns
            dataTable.Columns.Add("Brand", typeof(string));
            dataTable.Columns.Add("Sku", typeof(string));
            dataTable.Columns.Add("Description", typeof(string));
            dataTable.Columns.Add("Collection", typeof(string));
            dataTable.Columns.Add("Collections", typeof(List<CollectionName>));
            dataTable.Columns.Add("Availability", typeof(string));
            dataTable.Columns.Add("Total", typeof(int));
            dataTable.Columns.Add("Note", typeof(string));

        }

        /// <summary>
        /// Preloads all totals and collections for bulk operations.
        /// Call this once before processing multiple Grace items.
        /// </summary>
        private void EnsureDataCached()
        {
            cachedTotals ??= DataBase.GetAllLatestTotals();
            cachedCollections ??= DataBase.GetAllCollections();
        }

        private Total? GetCachedTotal(int graceId)
        {
            EnsureDataCached();
            return cachedTotals!.TryGetValue(graceId, out var total) ? total : null;
        }

        private List<CollectionName> GetCachedCollections(int graceId)
        {
            EnsureDataCached();
            return cachedCollections!.TryGetValue(graceId, out var collections) ? collections : [];
        }


        private void AddRow(Grace grace, int total, string collection, List<CollectionName> collections)
        {
            // Create a new row
            DataRow newRow = dataTable.NewRow();

            // Populate the row's fields
            newRow["Brand"] = grace.Brand;
            newRow["Sku"] = grace.Sku;
            newRow["Description"] = grace.Description;
            newRow["Collection"] = collection;
            newRow["Collections"] = collections;
            newRow["Availability"] = grace.Availability;
            newRow["Total"] = total;
            newRow["Note"] = grace.Note;
            dataTable.Rows.Add(newRow);
        }

        public DataTable CreateCollectionTable()
        {
            // Preload all data once to avoid N+1 queries
            EnsureDataCached();

            // get the collections
            Dictionary<string, List<Grace>> sortedKeys = DataBase.OrderedCollectionNames();

            // Loop through the sorted dictionary and write out the values grouped by key.
            foreach (KeyValuePair<string, List<Grace>> group in sortedKeys)
            {
                string key = group.Key;
                List<Grace> groupRows = group.Value;
                Grace[] sortedRows =
                [.. groupRows.Where(p => !p.Deleted).OrderBy(p => p.Brand).ThenBy(p => p.Sku)];

                foreach (Grace row in sortedRows)
                {
                    if (row == null || row.Sku == null)
                    {
                        continue;
                    }

                    // Use cached data instead of individual queries
                    var total = GetCachedTotal(row.ID);
                    int totalValue = total?.CurrentTotal ?? 0;
                    List<CollectionName> collections = GetCachedCollections(row.ID).FindAll(p => p.Name != key);
                    AddRow(row, totalValue, key, collections);
                }

            }

            return dataTable;
        }

        private int WriteCollection(string collection, List<Grace> rows,
            ExcelWorksheet worksheet)
        {
            int startRow = currentRow;
            endLastBlock = currentRow;
            int rowsWritten = 0;
            Grace[] sortedRows =
                [.. rows.OrderBy(p => p.Brand).ThenBy(p => p.Sku)];

            foreach (Grace row in sortedRows)
            {
                if (row == null || row.Sku == null)
                {
                    continue;
                }

                worksheet.Cells[currentRow, 1].Value = row.Brand;
                worksheet.Cells[currentRow, 2].Value = row.Sku;
                worksheet.Cells[currentRow, 3].Value = row.Description;
                worksheet.Cells[currentRow, 4].Value = collection;

                // Use cached collections instead of individual query
                List<CollectionName> collections = GetCachedCollections(row.ID);
                int i = 0;
                foreach (CollectionName c in collections)
                {
                    string col = c.Name;
                    // Don't write out the current collection
                    if (col.Equals(collection))
                    {
                        continue;
                    }
                    switch (i)
                    {
                        case 0:
                            worksheet.Cells[currentRow, 5].Value = col;
                            break;
                        case 1:
                            worksheet.Cells[currentRow, 6].Value = col;
                            break;
                        case 2:
                            worksheet.Cells[currentRow, 7].Value = col;
                            break;
                        case 3:
                            worksheet.Cells[currentRow, 8].Value = col;
                            break;
                        case 4:
                            worksheet.Cells[currentRow, 9].Value = col;
                            break;
                        default:
                            break;
                    }
                    i++;
                }

                worksheet.Cells[currentRow, 10].Value = row.Availability;
                // Use cached total instead of individual query
                var total = GetCachedTotal(row.ID);
                int totalValue = total?.CurrentTotal ?? 0;
                worksheet.Cells[currentRow, 11].Value = totalValue;

                // Highlight any negative totals by making the background
                // yellow
                if (totalValue < 0)
                {
                    worksheet.Cells[currentRow, 11].Style.Fill.PatternType = ExcelFillStyle.Solid;
                    worksheet.Cells[currentRow, 11].Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.Yellow);
                }

                // Put border around cells
                for (int columnIndex = 1; columnIndex < 12; columnIndex++)
                {
                    worksheet.Cells[currentRow, columnIndex].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                }
                currentRow++;
                currentPage++;
                rowsWritten++;

            }
            currentRow++;
            currentPage++;
            rowsWritten++;

            return rowsWritten;
        }

        private static void WritePrintHeader(ExcelWorksheet worksheet)
        {
            // Get the current date and format it as desired
            string currentDate = DateTime.Now.ToString("MMMM dd, yyyy");
            // Create a header string with the current date
            string headerText = $"Report for {currentDate}";

            // Set the header text in the worksheet
            worksheet.HeaderFooter.OddHeader.CenteredText = headerText;
            worksheet.HeaderFooter.OddHeader.RightAlignedText = currentDate;
            // Put the page number in the bottom right
            worksheet.HeaderFooter.OddFooter.RightAlignedText = "&P"; // "&P" is a placeholder for the page number

        }

        private void WriteHeader(ExcelWorksheet worksheet, int row)
        {
            // Set the height of the inserted row to 20
            worksheet.Row(row).Height = 60;

            // Add some data to the inserted row (modify as needed)
            worksheet.Cells[row, 1].Value = "Inserted Row Data";
            worksheet.Cells["A" + row].Value = "Brand";
            worksheet.Cells["B" + row].Value = "Item Number";
            worksheet.Cells["C" + row].Value = "Description";
            string spanIndex = "D" + row + ":I" + row;
            worksheet.Cells[spanIndex].Merge = true;
            worksheet.Cells[spanIndex].Value = "Collections";
            worksheet.Cells["J" + row].Value = "Reorder Status";
            worksheet.Cells["J" + row].Style.HorizontalAlignment.Equals(HorizontalAlignment.Center);
            worksheet.Cells["J" + row].Style.WrapText = true;
            worksheet.Cells["K" + row].Value = "Total";

            // Set the font size to 14 and make the text bold for the inserted row
            worksheet.Cells[row, 1, row, 10].Style.Font.Size = 16;
            worksheet.Cells[row, 11, row, 11].Style.Font.Size = 14;
            worksheet.Cells[row, 1, row, 11].Style.Font.Bold = true;
            worksheet.Cells[row, 11].Style.HorizontalAlignment.Equals(HorizontalAlignment.Center);
            worksheet.Cells[row, 11].Style.WrapText = true;

            currentRow++;
            currentPage++;

        }


        private void InsertHeader(ExcelWorksheet worksheet, int rowIndexToInsert)
        {
            worksheet.InsertRow(rowIndexToInsert, 1);

            // Set the height of the inserted row to 20
            WriteHeader(worksheet, rowIndexToInsert);

        }
        public void GenerateReport()
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            // Preload all data once to avoid N+1 queries
            EnsureDataCached();

            // Sort the keys alphabetically
            Dictionary<string, List<Grace>> sortedKeys = DataBase.OrderedCollectionNames();

            ExcelWorksheet worksheet = package.Workbook.Worksheets.Add("Report");
            worksheet.Cells.Style.Font.Size = 14;

            // Set the row height to 10 for all rows
            worksheet.DefaultRowHeight = Globals.GetInstance().RowHeight;

            currentRow = 1;
            currentPage = 1;
            WriteHeader(worksheet, 1);

            for (int columnIndex = 1; columnIndex < 12; columnIndex++)
            {
                worksheet.Column(columnIndex).Width = 20;

            }
            worksheet.Column(1).Width = 25;
            worksheet.Column(3).Width = 50;
            worksheet.Column(10).Width = 15;
            worksheet.Column(11).Width = 15;

            WritePrintHeader(worksheet);

            // Loop through the sorted dictionary and write out the values grouped by key.
            foreach (KeyValuePair<string, List<Grace>> group in sortedKeys)
            {
                var key = group.Key;
                var groupRows = group.Value;
                int rowsWritten = WriteCollection(key, groupRows, worksheet);

                var rowsPerPage = Globals.GetInstance().RowsPerPage;
                if (currentPage > rowsPerPage)
                {
                    worksheet.InsertRow(endLastBlock, 1);
                    //currentRow++;
                    worksheet.Row(endLastBlock).PageBreak = true;
                    currentPage = rowsWritten;
                    InsertHeader(worksheet, endLastBlock + 1);
                }
                worksheet.InsertRow(currentRow, 2);
                currentRow += 2;
                currentPage += 2;

            }

            using var cells = worksheet.Cells[1, 1, worksheet.Dimension.End.Row, 11];
            cells.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
        }
        public void WriteReport(string fileName)
        {

            // Save the Excel package to a file
            try
            {
                var fileInfo = new FileInfo(fileName);

                if (package != null)
                {
                    var worksheet = package.Workbook.Worksheets[0];


                    // Set the worksheet to portrait orientation
                    worksheet.PrinterSettings.Orientation = eOrientation.Landscape;

                    // Set the worksheet to legal paper size
                    worksheet.PrinterSettings.PaperSize = ePaperSize.Legal;

                    // Fit all columns to the page
                    worksheet.PrinterSettings.FitToPage = true;
                    worksheet.PrinterSettings.FitToWidth = 1; // 1 page wide
                    worksheet.PrinterSettings.FitToHeight = 0; // Auto height
                    worksheet.PrinterSettings.HorizontalCentered = true;
                    worksheet.PrinterSettings.LeftMargin = 0;
                    worksheet.PrinterSettings.RightMargin = 0;

                    package.SaveAs(fileInfo);
                }
            }
            catch (Exception ex)
            {
                // Display an alert dialog with the exception message
                MessageBox.Show($"There was a problem writing the file:\n\n{ex.Message}",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

    }
}
