using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using Masuit.Tools.Abstractions.Test.Tree;
using Xunit;

namespace Masuit.Tools.Database;

/// <summary>
/// DataTable帮助类
/// </summary>
public class DataTableHelperTest
{
    [Fact]
    public void CanListToDataTable()
    {
        var list = new List<MyClass3>
        {
            new MyClass3()
            {
                Id = 1,
                ParentId = 1
            }
        };
        var table = list.ToDataTable("Test");
        table.AddIdentityColumn();
        var hasRows = table.HasRows();
        var source = table.ToList<MyClass3>();
        var dataRows = table.Rows.GetDataRowArray();

        Assert.True(hasRows);
        Assert.Equal(1, source.Count);
        Assert.Equal(1, dataRows.Length);
        Assert.False(new List<MyClass3>().ToDataTable("Test").HasRows());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToDataTable_UsesHeaderSelectorForEmptyAndPopulatedLists(bool hasRows)
    {
        var rows = new List<HeaderRow>();
        if (hasRows)
        {
            rows.Add(new HeaderRow { Name = "value", Count = 2 });
        }

        var table = rows.ToDataTable(headerSelector: p =>
            p.GetCustomAttribute<DescriptionAttribute>() is { } description ? $"Selected {description.Description}" : null);

        Assert.Equal("Selected Display name", table.Columns[0].ColumnName);
        Assert.Equal("Selected Display count", table.Columns[1].ColumnName);
        Assert.Equal("Other", table.Columns[2].ColumnName);
        if (hasRows)
        {
            Assert.Equal("value", table.Rows[0][0]);
            Assert.Equal(2, table.Rows[0][1]);
        }
    }

    private sealed class HeaderRow
    {
        [Description("Display name")]
        public string Name { get; set; }

        [Description("Display count")]
        public int? Count { get; set; }

        public string Other { get; set; }
    }
}