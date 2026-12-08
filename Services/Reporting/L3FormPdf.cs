using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Proyecto_Laboratorios_Univalle.Helpers;

namespace Proyecto_Laboratorios_Univalle.Services.Reporting;

/// <summary>
/// FORM L3.3 v3.0 en PDF (QuestPDF, A4 vertical): replica la hoja «FORM L-3.3 (5)» de <c>wwwroot/templates/L3.xlsx</c>
/// con anchos A 40 · B 27 · C 21 · D 17 · E 8, bloque académico, recuadro «SOLO PERSONAL DE LABORATORIO», tabla de
/// 5 columnas (13 renglones como mínimo; con más líneas crece y repite el encabezado), firma y notas.
/// Si la práctica tiene misceláneos (consumibles), agrega una segunda hoja con el mismo encabezado y la tabla de
/// «Misceláneos (material de un solo uso)»: la Inge los recibe con otro formulario, aparte del L-3.
/// </summary>
public static class L3FormPdf
{
    private const int MinimumRows = 13;
    private const float RowHeight = 13;
    private const float Border = 0.75f;
    private static readonly string Yellow = "#FFFF00";
    private const string MiscTitle = "Misceláneos (material de un solo uso)";

    public static byte[] Generate(L3FormData data, byte[]? logo)
    {
        return Document.Create(container =>
        {
            RenderPage(container, data, logo, data.Lines, sectionTitle: null);
            if (data.MiscLines.Count > 0)
                RenderPage(container, data, logo, data.MiscLines, MiscTitle);
        }).GeneratePdf();
    }

    /// <summary>Una hoja del formulario: banner o título de sección, encabezado, tabla de líneas y pie de firmas.</summary>
    private static void RenderPage(IDocumentContainer container, L3FormData data, byte[]? logo,
        IReadOnlyList<L3FormLine> lines, string? sectionTitle)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.MarginHorizontal(1.5f, Unit.Centimetre);
            page.MarginVertical(1.1f, Unit.Centimetre);
            page.PageColor(Colors.White);
            page.DefaultTextStyle(x => x.FontSize(9).FontFamily(Fonts.Arial));

            page.Content().Column(col =>
            {
                if (sectionTitle != null)
                {
                    col.Item().PaddingBottom(8).Border(1.5f).BorderColor(Colors.Black).Background(Colors.Grey.Lighten4)
                        .Padding(6).AlignCenter().Text(sectionTitle).FontSize(11).Bold().FontColor(Colors.Grey.Darken4);
                }
                else if (!string.IsNullOrWhiteSpace(data.StatusBanner))
                {
                    var (bg, fg) = data.BannerIsDanger
                        ? (Colors.Red.Lighten4, Colors.Red.Darken3)
                        : (Colors.Orange.Lighten4, Colors.Orange.Darken4);
                    col.Item().PaddingBottom(8).Border(1.5f).BorderColor(fg).Background(bg).Padding(6)
                        .AlignCenter().Text(t =>
                        {
                            t.Span(data.StatusBanner).FontSize(11).Bold().FontColor(fg);
                            if (!string.IsNullOrWhiteSpace(data.StatusNote))
                                t.Span($"  ·  {data.StatusNote}").FontSize(8).FontColor(fg);
                        });
                }

                col.Item().Element(c => HeaderBlock(c, data, logo));
                col.Item().Element(c => ItemsTable(c, lines));
                col.Item().ShowEntire().Element(FooterBlock);
            });

            page.Footer().AlignRight().Text(t =>
            {
                t.Span($"{data.Code} · generado {BoliviaTime.Now:dd/MM/yyyy HH:mm} · página ").FontSize(7).FontColor(Colors.Grey.Medium);
                t.CurrentPageNumber().FontSize(7).FontColor(Colors.Grey.Medium);
                t.Span(" de ").FontSize(7).FontColor(Colors.Grey.Medium);
                t.TotalPages().FontSize(7).FontColor(Colors.Grey.Medium);
            });
        });
    }

    private static void Columns(TableColumnsDefinitionDescriptor c)
    {
        c.RelativeColumn(40);
        c.RelativeColumn(27);
        c.RelativeColumn(21);
        c.RelativeColumn(17);
        c.RelativeColumn(8);
    }

    private static IContainer Cell(IContainer c, string? background = null)
    {
        var cell = c.Border(Border).BorderColor(Colors.Black);
        if (background != null) cell = cell.Background(background);
        return cell.PaddingHorizontal(3).PaddingVertical(2).AlignMiddle();
    }

    private static void HeaderBlock(IContainer container, L3FormData d, byte[]? logo)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(Columns);

            // Filas 1–3: escudo (A1:A3) y títulos (B1:E1, B2:E2, B3:E3).
            var logoCell = table.Cell().Row(1).Column(1).RowSpan(3).Border(Border).Padding(3).AlignCenter().AlignMiddle();
            if (logo != null) logoCell.Height(52).Image(logo).FitArea();
            else logoCell.Text("UNIVALLE").Bold().FontSize(12);

            table.Cell().Row(1).Column(2).ColumnSpan(4).Element(c => Cell(c)).AlignCenter()
                .Text("UNIVERSIDAD DEL VALLE").Bold().FontSize(10);
            table.Cell().Row(2).Column(2).ColumnSpan(4).Element(c => Cell(c)).AlignCenter()
                .Text("SOLICITUD DE INSUMOS Y UTENSILIOS GASTRONÓMICOS").Bold().FontSize(10);
            table.Cell().Row(3).Column(2).ColumnSpan(4).Element(c => Cell(c)).MinHeight(22)
                .Text(d.LaboratoryTitle).Bold().FontSize(10);

            // Fila 4: código del formulario, versión y página.
            table.Cell().Row(4).Column(1).Element(c => Cell(c)).AlignCenter().Text("FORM L3.3").Bold().FontSize(11);
            table.Cell().Row(4).Column(2).ColumnSpan(2).Element(c => Cell(c)).AlignCenter().Text("Versión 3.0").FontSize(10);
            table.Cell().Row(4).Column(4).ColumnSpan(2).Element(c => Cell(c)).AlignCenter().Text(t =>
            {
                t.Span("Página 1 de ").FontSize(10);
                t.TotalPages().FontSize(10);
            });

            // Filas 5–15: etiqueta (A) y valor (B).
            var left = new (string Label, string? Value)[]
            {
                ("SEDE/ SUB SEDE: Cochabamba", d.Campus),
                ("FACULTAD", d.Faculty),
                ("DEPARTAMENTO", d.Department),
                ("CARRERA", d.Career),
                ("MATERIA", d.Subject),
                ("FECHA CRONOGRAMA", d.ScheduleDate),
                ("PRACTICA", d.Practice),
                ("DESCRIPCION DE PRACTICA", d.Description),
                ("GRUPO", d.Group),
                ("CODIGO ASIGNATURA", d.SubjectCode),
                ("DOCENTE/ESTUDIANTE:", d.Teacher)
            };
            for (var i = 0; i < left.Length; i++)
            {
                var row = (uint)(5 + i);
                var (label, value) = left[i];
                table.Cell().Row(row).Column(1).Element(c => Cell(c)).MinHeight(15).Text(label).FontSize(9);
                table.Cell().Row(row).Column(2).Element(c => Cell(c)).Text(value ?? string.Empty)
                    .FontSize(label.StartsWith("DESCRIPCION") ? 7.5f : 9);
            }

            // Filas 5–7: día, horario y laboratorio (etiqueta en amarillo como en la plantilla).
            var right = new (string Label, string? Value)[] { ("DIA", d.Day), ("HORARIO", d.Schedule), ("LABORATORIO", d.Laboratory) };
            for (var i = 0; i < right.Length; i++)
            {
                var row = (uint)(5 + i);
                table.Cell().Row(row).Column(3).Element(c => Cell(c, Yellow)).Text(right[i].Label).FontSize(9);
                table.Cell().Row(row).Column(4).ColumnSpan(2).Element(c => Cell(c)).AlignCenter()
                    .Text(right[i].Value ?? string.Empty).FontSize(9);
            }

            // Filas 8–12: recuadro del personal de laboratorio.
            table.Cell().Row(8).Column(3).ColumnSpan(3).Element(c => Cell(c)).AlignCenter()
                .Text("SOLO PERSONAL DE LABORATORIO").Bold().FontSize(8.5f);
            table.Cell().Row(9).Column(3).ColumnSpan(3).Element(c => Cell(c)).Text($"ENTREGADO POR: {d.DeliveredBy}").FontSize(9);
            table.Cell().Row(10).Column(3).ColumnSpan(3).Element(c => Cell(c)).Text($"RECIBIDO POR: {d.ReceivedBy}").FontSize(9);
            table.Cell().Row(11).Column(3).ColumnSpan(3).Element(c => Cell(c)).Text($"GESTIÓN: {d.Management}").FontSize(8.5f);
            table.Cell().Row(12).Column(3).ColumnSpan(3).Element(c => Cell(c)).Text($"Nro. DE SOLICITUD: {d.RequestNumber}").FontSize(8.5f);
            table.Cell().Row(13).Column(3).ColumnSpan(3).RowSpan(3).Border(Border).Text(string.Empty);
        });
    }

    private static void ItemsTable(IContainer container, IReadOnlyList<L3FormLine> lines)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(Columns);
            table.Header(h =>
            {
                h.Cell().Element(c => Cell(c)).Text("PRODUCTO").Bold().FontSize(9);
                h.Cell().Element(c => Cell(c)).AlignCenter().Text("CANTIDAD TOTAL").Bold().FontSize(9);
                h.Cell().Element(c => Cell(c)).AlignCenter().Text("UNIDAD").Bold().FontSize(9);
                h.Cell().Element(c => Cell(c)).AlignCenter().Text("DEVOLUCION").Bold().FontSize(9);
                h.Cell().Border(Border).PaddingVertical(2).AlignCenter().AlignMiddle().Text("SALDO").Bold().FontSize(7.5f);
            });

            foreach (var line in lines)
            {
                table.Cell().Element(c => Cell(c)).MinHeight(RowHeight).Column(c =>
                {
                    c.Item().Text(line.Product).FontSize(9);
                    if (!string.IsNullOrWhiteSpace(line.Note))
                        c.Item().Text(line.Note).FontSize(7).Italic().FontColor(Colors.Grey.Darken2);
                });
                table.Cell().Element(c => Cell(c)).AlignCenter().Text(L3FormBuilder.FormatQuantity(line.Quantity)).FontSize(9).Bold();
                table.Cell().Element(c => Cell(c)).AlignCenter().Text(line.Unit).FontSize(8);
                table.Cell().Element(c => Cell(c)).AlignCenter()
                    .Text(line.Returned is decimal r ? L3FormBuilder.FormatQuantity(r) : string.Empty).FontSize(9);
                table.Cell().Element(c => Cell(c)).AlignCenter()
                    .Text(line.Balance is decimal b ? L3FormBuilder.FormatQuantity(b) : string.Empty).FontSize(9);
            }

            // Renglones vacíos hasta completar los 13 de la plantilla (para anotar a mano).
            for (var i = lines.Count; i < MinimumRows; i++)
                for (var c = 0; c < 5; c++)
                    table.Cell().Element(x => Cell(x)).MinHeight(RowHeight).Text(string.Empty);
        });
    }

    private static void FooterBlock(IContainer container)
    {
        container.Column(col =>
        {
            col.Item().Border(Border).PaddingTop(16).PaddingBottom(2).AlignCenter().Column(c =>
            {
                c.Item().AlignCenter().Width(220).BorderBottom(0.75f).Text(string.Empty);
                c.Item().AlignCenter().PaddingTop(2).Text("FIRMA DEL DOCENTE").FontSize(9);
            });
            col.Item().Border(Border).PaddingHorizontal(4).PaddingVertical(2).Text(
                    "Las solicitudes deben realizarse con 24 horas de anticipación a la práctica. El material debe ser revisado " +
                    "antes de retirar de ventanilla, no se aceptan reclamos posteriores.")
                .Bold().FontSize(8.5f);
            col.Item().Height(5);
            col.Item().Border(Border).PaddingHorizontal(4).PaddingVertical(2).Text("El formulario deberá ser llenado por el Docente").FontSize(8.5f);
        });
    }
}
