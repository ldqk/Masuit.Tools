using System.ComponentModel;
using System.Reflection;
using ClosedXML.Excel;
using Masuit.Tools.AspNetCore.ModelBinder;
using Masuit.Tools.Database;
using Masuit.Tools.Excel;
using Masuit.Tools.Files;
using SharpCompress.IO;

var list = new List<MyClass>(){new MyClass(){A = "Value A"}};
var workbook = new XLWorkbook();
workbook.AddWorksheet(list.ToDataTable("Sheet1",headerSelector: p => p.GetCustomAttribute<DescriptionAttribute>()?.Description));
workbook.SaveAs(@"F:\1.xlsx");

internal class MyClass
{
    [Description("This is property A")]
    public string A { get; set; }
}