using System.Runtime.InteropServices;

namespace DdoddoConvert.Tests;

/// <summary>Creates the base Office documents for the tests.</summary>
static class Office
{
    static void Sta(Action a)
    {
        Exception? err = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { err = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err is not null) throw err;
    }

    public static void MakeDocx(string path) => Sta(() =>
    {
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application")!)!;
        try
        {
            app.Visible = false;
            dynamic doc = app.Documents.Add();
            doc.Content.Text = "또또파일변환기 시험 문서\r두 번째 줄 English 123";
            doc.SaveAs2(FileName: path, FileFormat: 16);
            doc.Close(SaveChanges: 0);
        }
        finally { app.Quit(SaveChanges: 0); Marshal.FinalReleaseComObject(app); }
    });

    /// <summary>Three pages (form feed = page break in Word).</summary>
    public static void MakeThreePageDocx(string path) => Sta(() =>
    {
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application")!)!;
        try
        {
            app.Visible = false;
            dynamic doc = app.Documents.Add();
            doc.Content.Text = "1쪽\f2쪽\f3쪽";
            doc.SaveAs2(FileName: path, FileFormat: 16);
            doc.Close(SaveChanges: 0);
        }
        finally { app.Quit(SaveChanges: 0); Marshal.FinalReleaseComObject(app); }
    });

    public static void MakeXlsx(string path) => Sta(() =>
    {
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("Excel.Application")!)!;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = false;
            dynamic wb = app.Workbooks.Add();
            dynamic ws = wb.Worksheets[1];
            ws.Cells[1, 1].Value = "이름";
            ws.Cells[1, 2].Value = "점수";
            ws.Cells[2, 1].Value = "가나다";
            ws.Cells[2, 2].Value = 10;
            wb.SaveAs(Filename: path, FileFormat: 51);
            wb.Close(SaveChanges: false);
        }
        finally { app.Quit(); Marshal.FinalReleaseComObject(app); }
    });

    /// <summary>A sheet far wider and longer than one page (40 columns, 150 rows) plus a chart sheet.</summary>
    public static void MakeWideXlsx(string path) => Sta(() =>
    {
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("Excel.Application")!)!;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = false;
            dynamic wb = app.Workbooks.Add();
            dynamic ws = wb.Worksheets[1];
            ws.Range["A1:AN150"].Formula = "=ROW()*COLUMN()";
            ws.PageSetup.Orientation = 1;      // portrait, 100%
            ws.PageSetup.Zoom = 100;
            dynamic chart = wb.Charts.Add();
            chart.SetSourceData(ws.Range["A1:C10"]);
            chart.PageSetup.Orientation = 1;
            wb.SaveAs(Filename: path, FileFormat: 51);
            wb.Close(SaveChanges: false);
        }
        finally { app.Quit(); Marshal.FinalReleaseComObject(app); }
    });

    public static void MakePptx(string path) => Sta(() =>
    {
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application")!)!;
        try
        {
            dynamic pres = app.Presentations.Add(0);       // WithWindow = false
            dynamic slide = pres.Slides.Add(1, 1);         // ppLayoutTitle
            slide.Shapes[1].TextFrame.TextRange.Text = "또또파일변환기 시험";
            pres.SaveAs(path, 24);
            pres.Close();
        }
        finally { if ((int)app.Presentations.Count == 0) app.Quit(); Marshal.FinalReleaseComObject(app); }
    });
}
