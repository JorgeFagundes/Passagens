
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal static class EstiloPassagens
{
    internal static readonly Color Fundo = Color.FromArgb(245, 247, 251);
    internal static readonly Color Texto = Color.FromArgb(28, 40, 60);
    internal static readonly Color Secundario = Color.FromArgb(74, 91, 117);
    internal static readonly Color Borda = Color.FromArgb(215, 223, 237);
    internal static readonly Color Destaque = Color.FromArgb(43, 76, 183);
    internal static readonly Color Selecao = Color.FromArgb(226, 235, 255);
    internal static readonly Color Cabecalho = Color.FromArgb(239, 243, 250);
    internal static readonly Color LinhaAlternada = Color.FromArgb(248, 250, 253);
    internal static readonly Color Verde = Color.FromArgb(13, 116, 82);
    internal static readonly Color Vermelho = Color.FromArgb(181, 52, 63);

    internal static void PintarForma(Graphics grafico, Rectangle area, int raio, Color fundo, Color borda)
    {
        if (area.Width < 3 || area.Height < 3) return;
        int d = System.Math.Min(raio * 2, System.Math.Min(area.Width, area.Height) - 1);
        var suavizacao = grafico.SmoothingMode;
        grafico.SmoothingMode = SmoothingMode.AntiAlias;
        using (var caminho = new GraphicsPath())
        using (var pincel = new SolidBrush(fundo))
        using (var caneta = new Pen(borda))
        {
            caminho.AddArc(area.Left, area.Top, d, d, 180, 90);
            caminho.AddArc(area.Right - d - 1, area.Top, d, d, 270, 90);
            caminho.AddArc(area.Right - d - 1, area.Bottom - d - 1, d, d, 0, 90);
            caminho.AddArc(area.Left, area.Bottom - d - 1, d, d, 90, 90);
            caminho.CloseFigure();
            grafico.FillPath(pincel, caminho);
            grafico.DrawPath(caneta, caminho);
        }
        grafico.SmoothingMode = suavizacao;
    }
}

internal sealed class CartaoPassagens : Panel
{
    internal int Raio = 15;
    internal bool EmFoco;

    internal CartaoPassagens()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        EstiloPassagens.PintarForma(e.Graphics, ClientRectangle, Raio, Color.White,
            EmFoco ? EstiloPassagens.Destaque : EstiloPassagens.Borda);
    }
}

internal sealed class BotaoPassagens : Button
{
    private readonly bool principal;
    private bool apontado;

    internal BotaoPassagens(string texto, bool destaque)
    {
        principal = destaque;
        Text = texto;
        AutoSize = true;
        Padding = new Padding(11, 6, 11, 6);
        Margin = new Padding(0, 2, 8, 3);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Opaque, false);
        BackColor = Color.White;
        Font = new Font("Segoe UI", 9.5f, destaque ? FontStyle.Bold : FontStyle.Regular);
    }

    protected override void OnMouseEnter(System.EventArgs e)
    {
        base.OnMouseEnter(e);
        apontado = true;
        Invalidate();
    }

    protected override void OnMouseLeave(System.EventArgs e)
    {
        base.OnMouseLeave(e);
        apontado = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        Color fundo = !Enabled ? EstiloPassagens.Cabecalho :
            principal ? (apontado ? Color.FromArgb(34, 63, 158) : EstiloPassagens.Destaque) :
            apontado ? EstiloPassagens.Selecao : Color.White;
        Color borda = Enabled && (Focused || principal) ? EstiloPassagens.Destaque : EstiloPassagens.Borda;
        Color texto = !Enabled ? Color.FromArgb(100, 113, 135) : principal ? Color.White : EstiloPassagens.Texto;
        EstiloPassagens.PintarForma(e.Graphics, ClientRectangle, 9, fundo, borda);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, texto,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), texto, fundo);
    }
}

