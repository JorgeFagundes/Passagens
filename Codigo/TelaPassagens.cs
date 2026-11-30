using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class TelaPassagens : Form
{
    private const string InicioLatam = "https://www.latamairlines.com/br/pt";
    private static readonly Color Fundo = Color.FromArgb(240, 245, 245);
    private static readonly Color Texto = Color.FromArgb(23, 55, 68);
    private static readonly Color Verde = Color.FromArgb(0, 107, 96);
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private readonly string leitor;
    private readonly string pasta;
    private readonly bool verificar;
    private readonly bool verificarSite;
    private readonly TabControl abas = new TabControl { Dock = DockStyle.Fill };
    private readonly TabPage painel = new TabPage("Pesquisa");
    private readonly TextBox origem = new TextBox { Text = "CGB", MaxLength = 3, CharacterCasing = CharacterCasing.Upper };
    private readonly TextBox destino = new TextBox { Text = "GIG", MaxLength = 3, CharacterCasing = CharacterCasing.Upper };
    private readonly DateTimePicker ida = CampoData(false);
    private readonly DateTimePicker volta = CampoData(true);
    private readonly NumericUpDown adultos = new NumericUpDown { Minimum = 1, Maximum = 9, Value = 1 };
    private readonly ComboBox modo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label mensagem = new Label { AutoSize = true };
    private readonly Button pesquisar = Botao("Pesquisar passagens", true);
    private readonly Button login = Botao("Entrar na LATAM", false);
    private readonly Button ler = Botao("Ler preços novamente", false);
    private readonly Button abrir = Botao("Abrir buscas no navegador", false);
    private readonly DataGridView tabela = new DataGridView();
    private readonly AbaLatam[] sites;
    private bool navegadorPronto;
    private Pesquisa ultimaPesquisa;
    private AbaLatam[] ultimosSites;
    internal int Saida { get; private set; }

    internal TelaPassagens(string pasta, bool verificar, bool verificarSite)
    {
        this.pasta = pasta;
        this.verificar = verificar;
        this.verificarSite = verificarSite;
        Saida = verificar || verificarSite ? 1 : 0;
        using (var arquivo = Inicio.AbrirRecurso("Passagens.latam.js"))
        using (var texto = new StreamReader(arquivo))
            leitor = texto.ReadToEnd().Replace("export function ", "function ");

        Text = "Passagens LATAM";
        Font = new Font("Segoe UI", 10F);
        ForeColor = Texto;
        BackColor = Fundo;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(780, 500);
        Size = new Size(1110, 720);
        if (verificar || verificarSite)
        {
            ShowInTaskbar = false;
            Opacity = 0;
        }

        modo.Items.AddRange(new object[] { "Reais e milhas", "Só em reais", "Só com milhas" });
        modo.SelectedIndex = 0;
        var amostra = new DateTime(2027, 2, 24);
        ida.Value = amostra >= DateTime.Today ? amostra : DateTime.Today.AddDays(14);
        volta.Value = ida.Value.AddDays(7);
        volta.Checked = true;
        pesquisar.Enabled = login.Enabled = ler.Enabled = abrir.Enabled = false;
        MontarPainel();
        sites = new[] { new AbaLatam(false), new AbaLatam(true) };
        abas.TabPages.Add(painel);
        foreach (var site in sites) abas.TabPages.Add(site.Pagina);
        Controls.Add(abas);
        pesquisar.Click += async (s, e) => await ExecutarPesquisa();
        ler.Click += async (s, e) => await AtualizarOfertas(false);
        abrir.Click += (s, e) => AbrirExternamente(ultimaPesquisa, ultimosSites);
        login.Click += (s, e) => {
            abas.SelectedTab = sites[0].Pagina;
            sites[0].Navegador.CoreWebView2.Navigate(InicioLatam);
        };
        mensagem.Text = "Preparando o navegador da LATAM…";
        Shown += async (s, e) => await CarregarNavegadores();
    }

    private void MontarPainel()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), BackColor = Fundo, ColumnCount = 1, RowCount = 6 };
        for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var titulo = new Label { Text = "Passagens", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 0, 0, 2) };
        titulo.Font = new Font(titulo.Font.FontFamily, 22, FontStyle.Bold);
        layout.Controls.Add(titulo, 0, 0);
        layout.Controls.Add(new Label {
            Text = "Consulte a LATAM em reais e em milhas. Preços por pessoa em cabine econômica.",
            AutoSize = true, Margin = new Padding(0, 0, 0, 14)
        }, 0, 1);

        var filtros = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 6, RowCount = 2, AutoSize = true, Margin = new Padding(0) };
        foreach (int proporcao in new[] { 12, 12, 20, 21, 12, 23 })
            filtros.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, proporcao));
        var nomes = new[] { "Origem (IATA)", "Destino (IATA)", "Ida", "Volta", "Adultos", "Tarifa" };
        var entradas = new Control[] { origem, destino, ida, volta, adultos, modo };
        for (int i = 0; i < entradas.Length; i++)
        {
            filtros.Controls.Add(new Label { Text = nomes[i], AutoSize = true }, i, 0);
            entradas[i].Dock = DockStyle.Fill;
            filtros.Controls.Add(entradas[i], i, 1);
        }
        layout.Controls.Add(filtros, 0, 2);
        var acoes = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        acoes.Controls.AddRange(new Control[] { pesquisar, login, ler, abrir });
        layout.Controls.Add(acoes, 0, 3);
        mensagem.Margin = new Padding(0, 12, 0, 10);
        mensagem.MaximumSize = new Size(960, 0);
        layout.SizeChanged += (s, e) => mensagem.MaximumSize = new Size(Math.Max(300, layout.ClientSize.Width - 44), 0);
        layout.Controls.Add(mensagem, 0, 4);

        tabela.Dock = DockStyle.Fill;
        tabela.BackgroundColor = Color.White;
        tabela.BorderStyle = BorderStyle.FixedSingle;
        tabela.ReadOnly = true;
        tabela.AllowUserToAddRows = false;
        tabela.AllowUserToDeleteRows = false;
        tabela.AllowUserToResizeRows = false;
        tabela.RowHeadersVisible = false;
        tabela.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        tabela.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        tabela.AlternatingRowsDefaultCellStyle.BackColor = Fundo;
        tabela.RowTemplate.Height = 31;
        foreach (var campo in new[] { "Tarifa", "Trecho", "Data", "Aeroportos", "Saída", "Chegada", "Preço por pessoa" })
            tabela.Columns.Add(campo, campo);
        tabela.Columns[6].FillWeight = 185;
        tabela.Columns[6].DefaultCellStyle.ForeColor = Verde;
        layout.Controls.Add(tabela, 0, 5);
        painel.Controls.Add(layout);
    }

    private static DateTimePicker CampoData(bool opcional)
    {
        return new DateTimePicker {
            Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy",
            MinDate = DateTime.Today, ShowCheckBox = opcional,
        };
    }

    private static Button Botao(string texto, bool destaque)
    {
        var botao = new Button {
            Text = texto, AutoSize = true, FlatStyle = FlatStyle.Flat,
            Padding = new Padding(9, 5, 9, 5),
            BackColor = destaque ? Verde : Color.White,
            ForeColor = destaque ? Color.White : Texto,
        };
        botao.FlatAppearance.BorderColor = destaque ? Verde : Color.FromArgb(168, 187, 192);
        return botao;
    }

    private async Task CarregarNavegadores()
    {
        try
        {
            string perfil = Path.Combine(pasta, verificar || verificarSite ? "PerfilTeste" : "Perfil");
            var ambiente = await CoreWebView2Environment.CreateAsync(null, perfil,
                new CoreWebView2EnvironmentOptions { Language = "pt-BR" });
            foreach (var site in sites)
            {
                abas.SelectedTab = site.Pagina;
                await site.Iniciar(ambiente, verificar);
            }
            abas.SelectedTab = painel;
            navegadorPronto = true;
            login.Enabled = true;
            mensagem.Text = "Informe sua busca. Para acessar ofertas da sua conta, entre na LATAM pelo botão acima.";
            if (verificar || verificarSite) await VerificarInstalacao();
        }
        catch (Exception erro)
        {
            abas.SelectedTab = painel;
            mensagem.Text = "O navegador do aplicativo não iniciou. A busca pode ser aberta no seu navegador padrão.";
            if (verificar || verificarSite) ConcluirVerificacao(false, erro.GetType().Name + ": " + erro.Message);
        }
        finally { if (!IsDisposed) pesquisar.Enabled = true; }
    }

    private Pesquisa LerFiltros()
    {
        var busca = new Pesquisa {
            Origem = origem.Text, Destino = destino.Text, Ida = ida.Value.Date,
            Volta = volta.Checked ? (DateTime?)volta.Value.Date : null, Adultos = (int)adultos.Value
        };
        if (!Regex.IsMatch(busca.Origem, "^[A-Z]{3}$") || !Regex.IsMatch(busca.Destino, "^[A-Z]{3}$") ||
            busca.Origem == busca.Destino)
            throw new ArgumentException("Informe os códigos de três letras de dois aeroportos diferentes.");
        if (busca.Volta.HasValue && busca.Volta.Value < busca.Ida)
            throw new ArgumentException("A data de volta deve ser igual ou posterior à ida.");
        return busca;
    }

    private async Task ExecutarPesquisa()
    {
        try { ultimaPesquisa = LerFiltros(); }
        catch (ArgumentException erro) { mensagem.Text = erro.Message; return; }
        ultimosSites = sites.Where(site => modo.SelectedIndex == 0 || site.Milhas == (modo.SelectedIndex == 2)).ToArray();
        abrir.Enabled = true;
        tabela.Rows.Clear();
        if (!navegadorPronto)
        {
            AbrirExternamente(ultimaPesquisa, ultimosSites);
            return;
        }
        foreach (var site in ultimosSites) site.Navegar(ultimaPesquisa);
        await AtualizarOfertas(true);
    }

    private async Task AtualizarOfertas(bool esperar)
    {
        if (ultimaPesquisa == null || ultimosSites == null) return;
        pesquisar.Enabled = ler.Enabled = login.Enabled = false;
        mensagem.Text = "Consultando preços nas abas da LATAM…";
        try
        {
            var leituras = await Task.WhenAll(ultimosSites.Select(site => Ler(site, ultimaPesquisa, esperar)));
            if (IsDisposed) return;
            tabela.Rows.Clear();
            for (int i = 0; i < leituras.Length; i++) Mostrar(ultimosSites[i], leituras[i]);
            mensagem.Text = string.Join("   •   ", leituras.Select((resultado, i) =>
                ultimosSites[i].Nome + ": " + Resumo(resultado)));
        }
        catch (Exception)
        {
            if (!IsDisposed) mensagem.Text = "A leitura não terminou. Confira as abas da LATAM e leia novamente.";
        }
        finally
        {
            if (!IsDisposed) pesquisar.Enabled = ler.Enabled = login.Enabled = true;
        }
    }

    private static string Resumo(Resultado resultado)
    {
        switch (resultado.estado)
        {
            case "pronto": return resultado.ofertas.Count + " oferta(s) exibida(s) · " + resultado.trecho;
            case "acesso": return "acesso restrito pela LATAM. Use o navegador padrão.";
            case "login": return "entre na LATAM na aba da consulta e leia novamente.";
            case "mudou": case "modo": return "a busca no site mudou. Pesquise novamente no painel.";
            case "sem-voos": return "a LATAM informou que não encontrou voos.";
            default: return "abra a aba, confira a busca e leia novamente.";
        }
    }

    private void Mostrar(AbaLatam site, Resultado resultado)
    {
        if (resultado.estado != "pronto") return;
        DateTime data;
        string dia = DateTime.TryParseExact(resultado.data, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out data) ? data.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "";
        foreach (var oferta in resultado.ofertas)
        {
            var preco = "R$ " + oferta.reais;
            if (!string.IsNullOrEmpty(oferta.milhas)) preco = oferta.milhas + " milhas + " + preco;
            tabela.Rows.Add(site.Nome, resultado.trecho == "ida" ? "Ida" : "Volta", dia,
                resultado.origem + " → " + resultado.destino, oferta.partida, oferta.chegada, preco);
        }
        tabela.ClearSelection();
    }

    private async Task<Resultado> Ler(AbaLatam site, Pesquisa busca, bool esperar)
    {
        string trecho = "(() => {" + leitor + "\nreturn lerOfertasNaAba(" +
            json.Serialize(busca.ParaLeitura()) + "," + json.Serialize(site.Milhas ? "milhas" : "reais") + ");})()";
        Resultado resultado = new Resultado { estado = "aguardando" };
        for (int tentativa = 0; tentativa < (esperar ? 14 : 1); tentativa++)
        {
            if (IsDisposed) break;
            if (!site.Carregando && (site.Http == 401 || site.Http == 403))
                return new Resultado { estado = "acesso" };
            if (!site.Carregando && AbaLatam.EhLogin(site.Navegador.Source))
                return new Resultado { estado = "login" };
            if (!site.Carregando && AbaLatam.EhListaDeOfertas(site.Navegador.Source))
            {
                try
                {
                    string bruto = await site.Navegador.CoreWebView2.ExecuteScriptAsync(trecho);
                    resultado = json.Deserialize<Resultado>(bruto) ?? resultado;
                }
                catch (Exception) { resultado = new Resultado { estado = "aguardando" }; }
                if (resultado.estado != "aguardando") break;
            }
            if (esperar) await Task.Delay(1500);
        }
        return resultado;
    }

    private void AbrirExternamente(Pesquisa busca, IEnumerable<AbaLatam> escolhidos)
    {
        if (busca == null || escolhidos == null) return;
        try
        {
            foreach (var site in escolhidos)
                Process.Start(new ProcessStartInfo(busca.Endereco(site.Milhas)) { UseShellExecute = true });
            mensagem.Text = "Buscas abertas na LATAM no navegador padrão.";
        }
        catch (Exception) { mensagem.Text = "Não foi possível abrir o navegador padrão."; }
    }

    private async Task VerificarInstalacao()
    {
        var busca = new Pesquisa {
            Origem = "CGB", Destino = "GIG", Ida = new DateTime(2027, 2, 24),
            Volta = new DateTime(2027, 3, 3), Adultos = 1
        };
        foreach (var site in sites) site.Navegar(busca);
        var lidas = await Task.WhenAll(sites.Select(site => Ler(site, busca, true)));
        if (verificarSite)
        {
            ConcluirVerificacao(true, string.Join("\n", lidas.Select((item, i) =>
                sites[i].Nome + ": " + item.estado + " | HTTP " + sites[i].Http +
                " | WebView2 " + sites[i].ErroWeb +
                (item.estado == "pronto" ? " | " + item.ofertas.Count + " oferta(s)"
                    + " | primeira oferta R$ " + item.ofertas[0].reais : ""))));
            return;
        }
        bool valido = lidas[0].estado == "pronto" && lidas[0].ofertas.Count == 1 &&
            lidas[0].ofertas[0].reais == "427,65" && lidas[1].estado == "pronto" &&
            lidas[1].ofertas.Count == 1 && lidas[1].ofertas[0].milhas == "11.184" && lidas[1].ofertas[0].reais == "48,75";
        if (valido)
        {
            for (int i = 0; i < sites.Length; i++) Mostrar(sites[i], lidas[i]);
            valido = tabela.Rows.Count == 2 && tabela.Rows[1].Cells[6].Value.ToString() == "11.184 milhas + R$ 48,75";
        }
        if (valido)
        {
            sites[1].Navegador.CoreWebView2.Navigate(busca.Endereco(true) + "&retorno_teste=1");
            var retorno = await Ler(sites[1], busca, true);
            valido = retorno.estado == "pronto" && retorno.trecho == "volta" &&
                retorno.origem == "GIG" && retorno.destino == "CGB" && retorno.ofertas[0].reais == "37,02";
        }
        ConcluirVerificacao(valido, "WebView2, ida em reais, ida em milhas, exibição e troca para a volta.");
    }

    private void ConcluirVerificacao(bool valido, string detalhe)
    {
        Saida = valido ? 0 : 1;
        File.WriteAllText(Path.Combine(pasta, "verificacao.txt"), (valido ? "OK\n" : "FALHA\n") + detalhe, Encoding.UTF8);
        Close();
    }
}

internal sealed class Resultado
{
    public string estado { get; set; }
    public string trecho { get; set; }
    public string origem { get; set; }
    public string destino { get; set; }
    public string data { get; set; }
    public Oferta idaSelecionada { get; set; }
    public List<Oferta> ofertas { get; set; }
}

internal sealed class Oferta
{
    public string partida { get; set; }
    public string chegada { get; set; }
    public int diasAteChegada { get; set; }
    public string reais { get; set; }
    public string milhas { get; set; }
}
