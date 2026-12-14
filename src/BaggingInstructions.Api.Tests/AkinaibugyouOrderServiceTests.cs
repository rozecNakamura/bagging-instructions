using System.Text;
using BaggingInstructions.Api.Services;

namespace BaggingInstructions.Api.Tests;

public class AkinaibugyouOrderServiceTests
{
    static AkinaibugyouOrderServiceTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static AkinaibugyouOrderRow Row(
        string location, string locationName, string directCode, string itemCode, string itemName,
        decimal qty, DateOnly date, string orderNo, long lineId) =>
        new()
        {
            SalesOrderLineId = lineId,
            CustomerCode = "31013000",
            LocationCode = location,
            BugyoCustomerCode = "31013000",
            CustomerName = "SOMPOケア",
            DirectDeliveryCode = directCode,
            LocationName = locationName,
            BugyoItemCode = itemCode,
            BugyoItemName = itemName,
            Quantity = qty,
            DeliveryDate = date,
            CustomerOrderNo = orderNo,
        };

    private static string[] Lines(byte[] bytes) =>
        Encoding.GetEncoding("shift_jis").GetString(bytes)
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void BuildCsvBytes_matches_spec_example()
    {
        var d11 = new DateOnly(2026, 11, 11);
        var d12 = new DateOnly(2026, 11, 12);
        var rows = new[]
        {
            Row("06", "関東センター", "3101300006", "33010518", "がんもの炊き合わせ　650ｇ SOMPO", 10m, d11, "12345", 1),
            Row("06", "関東センター", "3101300006", "33010471", "オクラの梅肉和え500ｇ／SOMPO", 20m, d11, "12345", 2),
            Row("06", "関東センター", "3101300006", "33010522", "高野豆腐の煮物　SOMPO", 30m, d11, "12345", 3),
            Row("05", "九州センター", "3101300005", "33010518", "がんもの炊き合わせ　650ｇ SOMPO", 20m, d12, "12346", 4),
            Row("05", "九州センター", "3101300005", "33010471", "オクラの梅肉和え500ｇ／SOMPO", 40m, d12, "12346", 5),
        };

        var lines = Lines(AkinaibugyouOrderService.BuildCsvBytes(rows));

        Assert.Equal(6, lines.Length);
        Assert.Equal("OBCD001,SSSS005,SSSS006,SSSS020,SSSS021,SSSS204,SSSS206,SSSS216,SSSS002,SSSS018,SSSS031,SSSS032,SSSS201,SSSS001", lines[0]);
        Assert.Equal("*,31013000,SOMPOケア,3101300006,関東センター,33010518,がんもの炊き合わせ　650ｇ SOMPO,10,2026/11/11,12345,,,0,0", lines[1]);
        Assert.Equal(",31013000,SOMPOケア,3101300006,関東センター,33010471,オクラの梅肉和え500ｇ／SOMPO,20,2026/11/11,12345,,,0,0", lines[2]);
        Assert.StartsWith(",", lines[3]);
        Assert.StartsWith("*,", lines[4]);
        Assert.StartsWith(",", lines[5]);
    }

    [Fact]
    public void BuildCsvBytes_starts_new_slip_when_order_no_or_date_changes()
    {
        var d = new DateOnly(2026, 11, 11);
        var rows = new[]
        {
            Row("06", "A", "", "1", "x", 1m, d, "100", 1),
            Row("06", "A", "", "2", "x", 1m, d, "101", 2),
            Row("06", "A", "", "3", "x", 1m, d.AddDays(1), "101", 3),
            Row("06", "A", "", "4", "x", 1m, d.AddDays(1), "101", 4),
        };

        var lines = Lines(AkinaibugyouOrderService.BuildCsvBytes(rows));

        Assert.StartsWith("*,", lines[1]);
        Assert.StartsWith("*,", lines[2]);
        Assert.StartsWith("*,", lines[3]);
        Assert.StartsWith(",", lines[4]);
    }

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    [InlineData("", "")]
    public void EscapeCsv_quotes_only_when_needed(string input, string expected) =>
        Assert.Equal(expected, AkinaibugyouOrderService.EscapeCsv(input));

    [Theory]
    [InlineData("10.000", "10")]
    [InlineData("1.50", "1.5")]
    [InlineData("0", "0")]
    public void FormatQuantity_drops_trailing_zeros(string input, string expected) =>
        Assert.Equal(expected, AkinaibugyouOrderService.FormatQuantity(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture)));
}
