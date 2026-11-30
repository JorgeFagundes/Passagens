using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal sealed class TelaFlexivel : Form
{
    private static readonly CultureInfo Brasil = CultureInfo.GetCultureInfo("pt-BR");
    private readonly CatalogoAeroportos catalogo = new CatalogoAeroportos();
    private readonly AbaLatam[] sites = { new AbaLatam(false), new AbaLatam(true) };
    private readonly ConsultaFlexivel[] consultas;
    private readonly JanelaLatam[] janelas;
    private bool[] prontos = { false, false };
    private readonly TextBox origem = new TextBox();
    private readonly TextBox destino = new TextBox();
    private readonly DateTimePicker deData = DataDaViagem();
    private readonly DateTimePicker ateData = DataDaViagem();
    private readonly NumericUpDown dias = new NumericUpDown { Minimum = 1, Maximum = 30, Value = 15 };
    private readonly NumericUpDown flex = new NumericUpDown { Minimum = 0, Maximum = 30, Value = 3 };
    private readonly NumericUpDown limiteResultados = new NumericUpDown { Minimum = 5, Maximum = 30, Value = 10 };
    private readonly Button inverter = Botao("⇄", false);
    private readonly ToolTip dicas = new ToolTip();
    private readonly NumericUpDown adultos = new NumericUpDown { Minimum = 1, Maximum = 9, Value = 1 };
    private readonly ComboBox escalas = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox modo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly DataGridView tabela = new DataGridView();
    private readonly Button buscar = Botao("Pesquisar viagens", true);
    private readonly Button parar = Botao("Parar", false);
    private readonly Button entrar = Botao("Entrar na LATAM", false);
    private readonly Button abrir = Botao("Ver datas na LATAM", false);
    private readonly Button detalharVolta = Botao("Detalhar volta", false);
    private readonly AndamentoBusca[] andamentos = { new AndamentoBusca(), new AndamentoBusca() };
    private readonly Label situacao = new Label { AutoSize = true };
    private readonly List<string> diagnostico = new List<string>();
    private readonly List<ViagemCotada> cotacoesGoogle = new List<ViagemCotada>();
    private readonly string pasta;
    private readonly bool teste;
    private readonly bool testeSite;
    private CancellationTokenSource operacao;
    private Pesquisa googleParaAbrir;
    private Pesquisa azulParaAbrir;
    private const int ModalidadeAzul = 5;
    private const int LimiteConsultasGoogle = 3;
    private readonly NavegadorGoogle[] navegadoresGoogle = new NavegadorGoogle[LimiteConsultasGoogle];
    private string colunaDeOrdenacao;
    private SortOrder sentidoDaOrdenacao;
    private bool usarNavegadorGoogle;
    internal int Saida { get; private set; }

    internal TelaFlexivel(string pasta, bool teste, bool testeSite)
    {
        this.pasta = pasta;
        this.teste = teste;
        this.testeSite = testeSite;
        this.Saida = teste || testeSite ? 1 : 0;
        consultas = sites.Select(site => new ConsultaFlexivel(site)).ToArray();
        janelas = sites.Select(site => new JanelaLatam(site)).ToArray();
        Text = "Passagens · Busca flexível";
        Font = new Font("Segoe UI", 10);
        ForeColor = EstiloPassagens.Texto;
        BackColor = EstiloPassagens.Fundo;
        var tela = Screen.PrimaryScreen.WorkingArea;
        MinimumSize = new Size(Math.Min(tela.Width, 780), Math.Min(tela.Height, 550));
        Size = new Size(Math.Min(tela.Width, 1210), Math.Min(tela.Height, 770));
        StartPosition = FormStartPosition.CenterScreen;
        if (teste || testeSite) { ShowInTaskbar = false; Opacity = 0; }
        var sugestoes = new AutoCompleteStringCollection();
        sugestoes.AddRange(catalogo.Sugestoes);
        foreach (var campo in new[] { origem, destino })
        {
            campo.AutoCompleteCustomSource = sugestoes;
            campo.AutoCompleteSource = AutoCompleteSource.CustomSource;
            campo.AutoCompleteMode = AutoCompleteMode.Suggest;
        }
        origem.Text = catalogo.Resolver("CGB").Descricao;
        destino.Text = catalogo.Resolver("GIG").Descricao;
        var exemplo = new DateTime(2027, 1, 1);
        var inicio = exemplo >= DateTime.Today ? exemplo : DateTime.Today;
        deData.Value = inicio;
        ateData.MinDate = inicio;
        ateData.Value = new DateTime(inicio.Year, inicio.Month, 1).AddMonths(1).AddDays(-1);
        deData.ValueChanged += (s, e) =>
        {
            ateData.MinDate = deData.Value.Date;
            ateData.Value = deData.Value.Date;
        };
        modo.Items.AddRange(new object[] {
            "Reais · Google Voos", "Milhas · LATAM", "Google Voos + milhas",
            "Reais · LATAM", "LATAM · reais + milhas", "Pontos · Azul"
        });
        modo.SelectedIndex = 0;
        escalas.Items.AddRange(new object[] { "Qualquer número", "Direto", "Até 1 parada", "Até 2 paradas" });
        escalas.SelectedIndex = 0;
        buscar.Enabled = entrar.Enabled = parar.Enabled = abrir.Enabled = false;
        MontarInterface();
        inverter.Click += (s, e) => InverterRota();
        modo.SelectedIndexChanged += (s, e) => {
            entrar.Visible = modo.SelectedIndex == 1 || modo.SelectedIndex == 2 || modo.SelectedIndex == 4;
            AtualizarFiltroEscalas();
            if (operacao == null) AtualizarBotaoCotacao();
        };
        entrar.Visible = false;
        buscar.Click += async (s, e) => await Pesquisar();
        parar.Click += (s, e) => { parar.Enabled = false; if (operacao != null) operacao.Cancel(); };
        entrar.Click += (s, e) => janelas[1].Mostrar(this, true);
        abrir.Click += (s, e) => AbrirSelecionada();
        detalharVolta.Visible = false;
        detalharVolta.Click += async (s, e) => await DetalharVolta();
        tabela.CurrentCellChanged += (s, e) => AtualizarBotaoCotacao();
        tabela.ColumnHeaderMouseClick += (s, e) => {
            var coluna = tabela.Columns[e.ColumnIndex];
            if (coluna.SortMode == DataGridViewColumnSortMode.Programmatic) AlternarOrdenacao(coluna.Name);
        };
        situacao.Text = "Preparando a busca em milhas…";
        Shown += async (s, e) => await Iniciar();
        FormClosing += (s, e) => {
            if (operacao == null) return;
            e.Cancel = true;
            operacao.Cancel();
            situacao.Text = "Interrompendo a busca. Feche novamente depois que ela parar.";
        };
        FormClosed += (s, e) => {
            foreach (var janela in janelas) janela.Dispose();
            foreach (var navegador in navegadoresGoogle)
                if (navegador != null) navegador.Dispose();
            dicas.Dispose();
        };
    }

    private void MontarInterface()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 16, 20, 16), ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label {
            Text = "Encontre as melhores datas", Font = new Font("Segoe UI", 23, FontStyle.Bold, GraphicsUnit.Point),
            AutoSize = true, Margin = new Padding(2, 0, 0, 3)
        }, 0, 0);
        layout.Controls.Add(new Label {
            Text = "Ida e volta dentro do período escolhido. Os dois dias contam na duração.",
            ForeColor = EstiloPassagens.Secundario, AutoSize = true, Margin = new Padding(4, 0, 0, 13)
        }, 0, 1);

        inverter.Size = new Size(42, 38);
        inverter.AutoSize = false;
        inverter.Font = new Font("Segoe UI Symbol", 17, FontStyle.Bold);
        inverter.AccessibleName = "Inverter origem e destino";
        dicas.SetToolTip(inverter, "Inverter origem e destino");
        dicas.SetToolTip(limiteResultados, "Escolha quantas opções mostrar por modalidade antes de pesquisar. Limite de 5 a 30.");
        dicas.SetToolTip(escalas, "O limite de escalas do Google Voos vale para cada trecho da viagem.");
        var filtros = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            Padding = new Padding(12, 8, 12, 9), BackColor = Color.Transparent };
        filtros.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filtros.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        filtros.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        filtros.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        filtros.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        filtros.Controls.Add(Campos(new[] { 50, 0, 50 }, new[] { "Origem", "", "Destino" },
            new Control[] { origem, inverter, destino }), 0, 0);
        filtros.Controls.Add(Campos(new[] { 22, 22, 12, 16, 14, 14 },
            new[] { "De", "Até", "Dias", "Flexib. ±", "Adultos", "Opções" },
            new Control[] { deData, ateData, dias, flex, adultos, limiteResultados }), 0, 1);
        filtros.Controls.Add(Campos(new[] { 38, 62 }, new[] { "Escalas", "Tarifa" },
            new Control[] { escalas, modo }), 0, 2);
        var acoes = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(4, 6, 2, 0),
            BackColor = Color.Transparent };
        acoes.Controls.AddRange(new Control[] { buscar, parar, detalharVolta, abrir, entrar });
        filtros.Controls.Add(acoes, 0, 3);

        var painelFiltros = new CartaoPassagens { Height = 248,
            Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 9) };
        painelFiltros.Controls.Add(filtros);
        layout.Controls.Add(painelFiltros, 0, 2);
        var progresso = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2 };
        progresso.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var andamento in andamentos) progresso.Controls.Add(andamento);
        layout.Controls.Add(progresso, 0, 3);
        situacao.Margin = new Padding(4, 3, 4, 9);
        situacao.ForeColor = EstiloPassagens.Secundario;
        situacao.TextChanged += (s, e) => situacao.Visible = situacao.Text.Length > 0;
        layout.Resize += (s, e) => situacao.MaximumSize = new Size(Math.Max(240, layout.ClientSize.Width - 49), 0);
        layout.Controls.Add(situacao, 0, 4);

        tabela.Dock = DockStyle.Fill;
        tabela.BackgroundColor = Color.White;
        tabela.BorderStyle = BorderStyle.None;
        tabela.GridColor = EstiloPassagens.Borda;
        tabela.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        tabela.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        tabela.EnableHeadersVisualStyles = false;
        tabela.ReadOnly = true;
        tabela.AllowUserToAddRows = tabela.AllowUserToDeleteRows = tabela.AllowUserToResizeRows = false;
        tabela.RowHeadersVisible = false;
        tabela.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        tabela.MultiSelect = false;
        tabela.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        tabela.RowTemplate.Height = 36;
        tabela.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        tabela.ColumnHeadersHeight = 38;
        tabela.ColumnHeadersDefaultCellStyle.BackColor = EstiloPassagens.Cabecalho;
        tabela.ColumnHeadersDefaultCellStyle.ForeColor = EstiloPassagens.Secundario;
        tabela.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        tabela.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 2, 5, 2);
        tabela.DefaultCellStyle.Padding = new Padding(6, 5, 5, 5);
        tabela.DefaultCellStyle.ForeColor = EstiloPassagens.Texto;
        tabela.DefaultCellStyle.SelectionForeColor = EstiloPassagens.Texto;
        tabela.DefaultCellStyle.SelectionBackColor = EstiloPassagens.Selecao;
        tabela.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        tabela.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
        tabela.AlternatingRowsDefaultCellStyle.BackColor = EstiloPassagens.LinhaAlternada;

        string[] nomes = { "Rota", "Ida", "Volta", "Dias", "Preço ida", "Preço volta", "Preço total", "Cotação", "Bagagem incluída" };
        int[] minimos = { 72, 78, 78, 52, 59, 59, 81, 58, 158 };
        int[] pesos = { 86, 142, 142, 43, 77, 77, 102, 85, 147 };
        for (int i = 0; i < nomes.Length; i++)
        {
            var coluna = tabela.Columns[tabela.Columns.Add(nomes[i], nomes[i])];
            coluna.SortMode = i >= 1 && i <= 3 ? DataGridViewColumnSortMode.Programmatic : DataGridViewColumnSortMode.NotSortable;
            coluna.MinimumWidth = minimos[i];
            coluna.FillWeight = pesos[i];
        }
        tabela.Columns["Ida"].HeaderCell.ToolTipText = "Ordenar pela duração do voo de ida";
        tabela.Columns["Volta"].HeaderCell.ToolTipText = "Ordenar pela duração do voo de volta";
        tabela.Columns["Dias"].HeaderCell.ToolTipText = "Ordenar pela duração da viagem em dias";
        tabela.Columns["Preço total"].DefaultCellStyle.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        tabela.Columns["Bagagem incluída"].HeaderText = "Bagagem";
        tabela.CellPainting += PintarBagagem;
        var painelResultados = new CartaoPassagens { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(5) };
        painelResultados.Controls.Add(tabela);
        layout.Controls.Add(painelResultados, 0, 5);
        Controls.Add(layout);
    }

    private void InverterRota()
    {
        string anterior = origem.Text;
        origem.Text = destino.Text;
        destino.Text = anterior;
    }

    private static DateTimePicker DataDaViagem()
    {
        return new DateTimePicker {
            Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy",
            MinDate = DateTime.Today, MaxDate = DateTime.Today.AddYears(1)
        };
    }

    private static TableLayoutPanel Campos(int[] proporcoes, string[] nomes, Control[] campos)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = nomes.Length, RowCount = 2,
            Margin = new Padding(0, 0, 0, 3), BackColor = Color.Transparent };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < nomes.Length; i++)
        {
            if (proporcoes[i] == 0)
            {
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
                campos[i].Anchor = AnchorStyles.None;
                layout.Controls.Add(campos[i], i, 1);
                continue;
            }
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, proporcoes[i]));
            layout.Controls.Add(new Label { Text = nomes[i], ForeColor = EstiloPassagens.Secundario,
                AutoSize = true, Margin = new Padding(4, 3, 2, 3) }, i, 0);
            var campo = campos[i];
            campo.AccessibleName = nomes[i];
            campo.ForeColor = EstiloPassagens.Texto;
            var texto = campo as TextBox;
            if (texto != null) texto.BorderStyle = BorderStyle.None;
            var numero = campo as NumericUpDown;
            if (numero != null) numero.BorderStyle = BorderStyle.None;
            var caixa = campo as ComboBox;
            if (caixa != null) caixa.FlatStyle = FlatStyle.Flat;
            if (campo is DateTimePicker) campo.Font = new Font("Segoe UI", 9.2f);

            var moldura = new CartaoPassagens { Dock = DockStyle.Fill, Height = 38,
                Margin = new Padding(3, 0, 3, 0), Padding = new Padding(8, 0, 8, 0), Raio = 9 };
            campo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            moldura.Controls.Add(campo);
            moldura.Layout += (s, e) => campo.SetBounds(moldura.Padding.Left,
                (moldura.ClientSize.Height - campo.Height) / 2,
                Math.Max(0, moldura.ClientSize.Width - moldura.Padding.Horizontal), campo.Height);
            campo.Enter += (s, e) => { moldura.EmFoco = true; moldura.Invalidate(); };
            campo.Leave += (s, e) => { moldura.EmFoco = false; moldura.Invalidate(); };
            layout.Controls.Add(moldura, i, 1);
        }
        return layout;
    }

    private async Task Iniciar()
    {
        try
        {
            prontos = await Task.WhenAll(IniciarCanal(false), IniciarCanal(true));
            if (teste || testeSite)
            {
                if (prontos.All(p => p)) await Verificar();
                else TerminarTeste(false, "Não foi possível abrir as duas sessões do navegador.");
                return;
            }
            buscar.Enabled = true;
            entrar.Enabled = prontos[1];
            situacao.Text = prontos[1]
                ? "O Google Voos pesquisa em reais sem login. Para milhas, entre na LATAM."
                : "Google Voos disponível. Para a LATAM, confira o Microsoft Edge WebView2 Runtime.";
        }
        catch (Exception erro)
        {
            if (teste || testeSite) TerminarTeste(false, erro.GetType().Name + ": " + erro.Message);
            else situacao.Text = "O navegador do aplicativo não iniciou. Verifique o Microsoft Edge WebView2 Runtime.";
        }
    }

    private async Task<bool> IniciarCanal(bool milhas)
    {
        int canal = milhas ? 1 : 0;
        try
        {
            janelas[canal].Preparar(this);
            string perfilMilhas = teste || testeSite ? "PerfilTesteMilhas" : "Perfil";
            string perfilReais = teste || testeSite ? "PerfilTesteReais" : "PerfilReais";
            var ambiente = await CoreWebView2Environment.CreateAsync(null, Path.Combine(pasta, milhas ? perfilMilhas : perfilReais),
                new CoreWebView2EnvironmentOptions { Language = "pt-BR" });
            await sites[canal].Iniciar(ambiente, teste, true, privado: !milhas);
            return sites[canal].Navegador.CoreWebView2.Profile.IsInPrivateModeEnabled == !milhas;
        }
        catch { return false; }
    }

    private async Task Pesquisar()
    {
        Aeroporto de = catalogo.Resolver(origem.Text);
        Aeroporto para = catalogo.Resolver(destino.Text);
        if (de == null || para == null || de.Siglas.Intersect(para.Siglas).Any())
        {
            situacao.Text = "Escolha uma origem e um destino diferentes entre as sugestões.";
            return;
        }
        if (ateData.Value.Date < deData.Value.Date)
        {
            situacao.Text = "A data final deve ser igual ou posterior à data inicial.";
            return;
        }
        var periodos = PlanejarViagens.Datas(deData.Value, ateData.Value, (int)dias.Value, (int)flex.Value, DateTime.Today);
        if (periodos.Count == 0)
        {
            situacao.Text = "Nenhuma viagem cabe nesse período. Ajuste as datas, a duração ou a flexibilidade.";
            return;
        }
        int modalidade = modo.SelectedIndex;
        bool usarGoogle = modalidade == 0 || modalidade == 2;
        bool usarMilhas = modalidade == 1 || modalidade == 2 || modalidade == 4;
        bool usarAzul = modalidade == ModalidadeAzul;
        bool usarReais = modalidade != 1 && !usarAzul;
        int duracao = (int)dias.Value;
        int? maximoEscalas = usarGoogle && escalas.SelectedIndex > 0 ? (int?)(escalas.SelectedIndex - 1) : null;
        var pares = (from a in de.Siglas from b in para.Siglas from p in periodos
                     select new Pesquisa { Origem = a, Destino = b, Ida = p.Ida, Volta = p.Volta,
                         Adultos = (int)adultos.Value, MaximoEscalas = maximoEscalas }).ToList();
        var paresGoogle = usarGoogle ? pares.OrderBy(p => Math.Abs(p.Dias - duracao)).ThenBy(p => p.Ida).ToList() : null;
        googleParaAbrir = usarGoogle ? paresGoogle[0] : null;
        var paresAzul = usarAzul ? pares.OrderBy(p => Math.Abs(p.Dias - duracao)).ThenBy(p => p.Ida).ToList() : null;
        azulParaAbrir = usarAzul ? paresAzul[0] : null;
        int total = 0;
        DefinirOrdenacao(null, SortOrder.None);
        tabela.Rows.Clear();
        tabela.Columns["Preço ida"].Visible = tabela.Columns["Preço volta"].Visible = !usarGoogle || usarMilhas;
        AtualizarBotaoCotacao();
        diagnostico.Clear();
        if (usarMilhas) janelas[1].Ocultar();
        buscar.Enabled = false;
        entrar.Enabled = prontos[1] && !usarMilhas;
        parar.Enabled = true;
        foreach (var andamento in andamentos) andamento.Visible = false;
        operacao = new CancellationTokenSource();
        AtualizarBotaoCotacao();
        try
        {
            situacao.Text = usarReais && usarMilhas ? "Reais e milhas em paralelo." : "Consultando preços…";
            var tarefas = new List<Task<int>>();
            if (usarReais) tarefas.Add(usarGoogle ? ExecutarGoogle(paresGoogle, operacao.Token) :
                ExecutarModalidade(pares, false, duracao, operacao.Token));
            if (usarMilhas) tarefas.Add(ExecutarModalidade(pares, true, duracao, operacao.Token));
            if (usarAzul) tarefas.Add(ExecutarAzul(paresAzul, operacao.Token));
            total = (await Task.WhenAll(tarefas)).Sum();
        }
        finally
        {
            int modalidades = (usarReais ? 1 : 0) + (usarMilhas ? 1 : 0) + (usarAzul ? 1 : 0);
            situacao.Text = usarGoogle && !usarMilhas ? "" :
                total + " de " + (pares.Count * modalidades) + " pares com resposta. Até " +
                limiteResultados.Value + " opções por modalidade.";
            SalvarDiagnostico();
            operacao.Dispose();
            operacao = null;
            parar.Enabled = false;
            buscar.Enabled = true;
            entrar.Enabled = prontos[1];
            AtualizarBotaoCotacao();
        }
    }

    private void AtualizarFiltroEscalas()
    {
        escalas.Enabled = operacao == null && (modo.SelectedIndex == 0 || modo.SelectedIndex == 2);
    }

    private NavegadorGoogle NavegadorGoogleDoCanal(int canal)
    {
        if (navegadoresGoogle[canal] == null) navegadoresGoogle[canal] = new NavegadorGoogle();
        return navegadoresGoogle[canal];
    }

    private async Task<RespostaGoogle> BuscarGoogle(Pesquisa pesquisa, CancellationToken cancelar,
        VooGoogle ida = null, int canal = 0)
    {
        RespostaGoogle direta = null;
        if (!usarNavegadorGoogle)
        {
            direta = await ConsultaGoogle.Buscar(pesquisa, cancelar, ida);
            if (direta.Estado != "google-indisponivel" && direta.Estado != "cliente-indisponivel" &&
                direta.Estado != "sem-tarifa")
                return direta;
        }

        string perfil = Path.Combine(pasta, "PerfilGoogle");
        var resposta = await NavegadorGoogleDoCanal(canal).Buscar(this, perfil, pesquisa, cancelar, ida);
        resposta.ViaNavegador = true;
        if (resposta.Estado == "pronto" || resposta.Estado == "sem-tarifa" ||
            resposta.Estado == "sem-voos")
            usarNavegadorGoogle = true;
        if (direta != null && (resposta.Estado == "navegador-indisponivel" || resposta.Estado == "tempo-esgotado" ||
            resposta.Estado == "formato" || resposta.Estado == "filtros-divergentes"))
            return direta;
        return resposta;
    }

    private async Task<int> ExecutarGoogle(List<Pesquisa> pares, CancellationToken cancelar,
        Func<Pesquisa, CancellationToken, VooGoogle, Task<RespostaGoogle>> buscarGoogle = null,
        Func<ViagemCotada, CancellationToken, Task<ResumoBagagemGoogle>> buscarBagagem = null)
    {
        Func<int, Pesquisa, CancellationToken, VooGoogle, Task<RespostaGoogle>> consultarGoogle;
        if (buscarGoogle == null)
        {
            consultarGoogle = (canal, pesquisa, token, ida) => BuscarGoogle(pesquisa, token, ida, canal);
            if (buscarBagagem == null) buscarBagagem = BuscarBagagem;
        }
        else consultarGoogle = (canal, pesquisa, token, ida) => buscarGoogle(pesquisa, token, ida);

        int limite = (int)limiteResultados.Value;
        var andamento = andamentos[0];
        andamento.Visible = andamento.Barra.Visible = true;
        andamento.Barra.Style = ProgressBarStyle.Continuous;
        andamento.Barra.Value = 0;
        andamento.Barra.Maximum = pares.Count;
        andamento.Mensagem.Text = "Google Voos · Consultando preços de ida e volta…";
        var melhores = new List<ViagemCotada>();
        cotacoesGoogle.Clear();
        int proximo = 0, simultaneas = LimiteConsultasGoogle, errosSeguidos = 0;
        bool acessoPermitido = true;
        bool interrompeuBuscaDePrecos = false;
        string observacao = "";
        string observacaoVoltas = "";
        var respostas = new Dictionary<Pesquisa, RespostaGoogle>();
        var repetir = new Queue<Pesquisa>();
        using (var lote = CancellationTokenSource.CreateLinkedTokenSource(cancelar))
        {
            Func<int, Pesquisa, int, Task<RespostaGoogle>> cotar = async (canal, par, tentativa) =>
            {
                var resposta = await consultarGoogle(canal, par, lote.Token, null);
                lote.Token.ThrowIfCancellationRequested();
                Registrar(par, "Google Voos", resposta.ViaListaCarregada ? "Lista carregada" :
                    resposta.ViaNavegador ? "Navegador integrado" : "Ida e volta",
                    tentativa, resposta.Diagnostico, resposta.Http);
                respostas[par] = resposta;
                errosSeguidos = PodeRepetirGoogle(resposta) ? errosSeguidos + 1 : 0;
                if (resposta.Total.HasValue)
                {
                    cotacoesGoogle.AddRange(resposta.Cotacoes().Select(opcao => new ViagemCotada {
                        Pesquisa = par, TotalGoogle = opcao.Total, IdaGoogle = opcao.Voo
                    }));
                    melhores = SelecionarMelhores(cotacoesGoogle, limite).ToList();
                    MostrarMelhores(melhores, false);
                }
                if (resposta.Estado == "acesso" || resposta.Estado == "cliente-indisponivel")
                {
                    acessoPermitido = false;
                    observacao = resposta.Estado == "acesso" ? "O Google limitou o acesso. A busca foi interrompida." :
                        "Não foi possível consultar o Google Voos pelo navegador.";
                    lote.Cancel();
                }
                andamento.Barra.Value = respostas.Count;
                andamento.Mensagem.Text = "Google Voos · " + respostas.Count + "/" + pares.Count +
                    " consultados · " + respostas.Values.Count(r => r.Total.HasValue) + " pares com preço";
                return resposta;
            };

            // Um erro transitório encerra o paralelismo. Os pares novos são consultados antes das retentativas.
            Func<int, int, bool, Task> consultar = async (canal, ate, emParalelo) =>
            {
                while (canal < simultaneas && proximo < ate && !lote.IsCancellationRequested)
                {
                    var par = pares[proximo++];
                    var resposta = await cotar(canal, par, 1);
                    if (!PodeRepetirGoogle(resposta)) continue;
                    repetir.Enqueue(par);
                    if (emParalelo) simultaneas = 0;
                    else if (!teste && proximo < ate)
                        await Task.Delay(500 * Math.Min(errosSeguidos, 4), lote.Token);
                }
            };

            try
            {
                await consultar(0, 1, true);
                if (!lote.IsCancellationRequested)
                    await Task.WhenAll(Enumerable.Range(0, simultaneas)
                        .Select(canal => consultar(canal, pares.Count, true)));

                if (!lote.IsCancellationRequested && proximo < pares.Count)
                {
                    simultaneas = 1;
                    if (!teste) await Task.Delay(900, lote.Token);
                    await consultar(0, pares.Count, false);
                }

                int totalRepetir = repetir.Count;
                for (int i = 1; repetir.Count > 0 && !lote.IsCancellationRequested; i++)
                {
                    var par = repetir.Dequeue();
                    andamento.Mensagem.Text = "Google Voos · Nova tentativa " + i + " de " + totalRepetir +
                        " · " + DatasDoPar(par);
                    if (!teste) await Task.Delay(900 * Math.Max(1, Math.Min(errosSeguidos, 3)), lote.Token);
                    await cotar(0, par, 2);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!cancelar.IsCancellationRequested)
                {
                    observacao = "A busca de preços foi interrompida por um erro ao ler o Google Voos.";
                    interrompeuBuscaDePrecos = true;
                }
            }
        }

        if (acessoPermitido && !cancelar.IsCancellationRequested && melhores.Count > 0)
        {
            var voltasTentadas = new HashSet<ViagemCotada>();
            int falhasBagagem = 0;
            andamento.Barra.Value = 0;
            andamento.Barra.Maximum = melhores.Count;
            try
            {
                if (interrompeuBuscaDePrecos)
                {
                    andamento.Mensagem.Text = "Google Voos · Conferindo as voltas das cotações encontradas…";
                    await Task.Delay(2000, cancelar);
                }

                while (true)
                {
                    cancelar.ThrowIfCancellationRequested();
                    var viagem = melhores.FirstOrDefault(v => PodeConsultarVolta(v) && !voltasTentadas.Contains(v));
                    if (viagem != null)
                    {
                        voltasTentadas.Add(viagem);
                        andamento.Mensagem.Text = "Google Voos · Conferindo a volta de " + DatasDoPar(viagem.Pesquisa);
                        var resposta = await ConsultarVoltaGoogle(viagem, cancelar,
                            (par, token, ida) => consultarGoogle(0, par, token, ida));
                        if (resposta.Estado == "acesso")
                        {
                            observacaoVoltas = "O Google limitou a consulta das voltas.";
                            break;
                        }
                    }
                    else
                    {
                        if (buscarBagagem == null || falhasBagagem >= 3) break;
                        viagem = melhores.FirstOrDefault(PodeConsultarBagagem);
                        if (viagem == null) break;

                        andamento.Mensagem.Text = "Google Voos · Conferindo preço e bagagem de " + DatasDoPar(viagem.Pesquisa);
                        var resumo = await buscarBagagem(viagem, cancelar);
                        cancelar.ThrowIfCancellationRequested();
                        RegistrarBagagemGoogle(viagem, resumo);
                        if (resumo.Estado == "acesso")
                        {
                            observacaoVoltas = "O Google limitou a consulta de bagagem.";
                            break;
                        }
                        if (resumo.Estado == "pronto" || resumo.Estado == "sem-bagagem") falhasBagagem = 0;
                        else if (++falhasBagagem == 3 || resumo.Estado == "navegador-indisponivel")
                        {
                            falhasBagagem = 3;
                            observacaoVoltas = "Parte da bagagem ficou sem confirmação.";
                        }
                    }

                    // O total do resumo também pode alterar a ordem e trazer novas opções para a tabela.
                    melhores = SelecionarMelhores(cotacoesGoogle, limite).ToList();
                    MostrarMelhores(melhores, false);
                    andamento.Barra.Value = melhores.Count(v =>
                        (!PodeConsultarVolta(v) || voltasTentadas.Contains(v)) &&
                        (buscarBagagem == null || !PodeConsultarBagagem(v)));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { observacaoVoltas = "Não foi possível concluir a conferência dos voos."; }
        }

        andamento.Barra.Visible = false;
        if (cancelar.IsCancellationRequested) observacao = "Busca interrompida.";
        int comPreco = respostas.Values.Count(r => r.Total.HasValue);
        int semVoos = respostas.Values.Count(r => r.Estado == "sem-voos");
        int errosDoGoogle = respostas.Values.Count(PodeRepetirGoogle);
        int pendentes = respostas.Count - comPreco - semVoos - errosDoGoogle;
        int semTentativa = pares.Count - proximo;
        int semResposta = proximo - respostas.Count;
        int comResumoDeBagagem = melhores.Count(v => v.BagagemGoogle != null && v.BagagemGoogle.MostrarResumoDosVoos);
        andamento.Mensagem.Text = "Google Voos · " + respostas.Count + " de " + pares.Count +
            " pares consultados · " + comPreco + " com preço. " +
            (semVoos > 0 ? semVoos + " sem voo. " : "") +
            (errosDoGoogle > 0 ? errosDoGoogle + " com erro do serviço. " : "") +
            (pendentes > 0 ? pendentes + " sem preço legível. " : "") +
            (semTentativa > 0 ? semTentativa + " sem tentativa. " : "") +
            (semResposta > 0 ? semResposta + " não concluídos. " : "") +
            (melhores.Count > 0 ? melhores.Count(v => v.VoltaGoogle != null) + " de " + melhores.Count +
                " voltas confirmadas. " : "") +
            (buscarBagagem != null && melhores.Count > 0 ?
                melhores.Count(v => v.BagagemGoogle != null && v.BagagemGoogle.Estado == "pronto") +
                " de " + melhores.Count + " com dados de bagagem para o preço exibido. " : "") +
            (comResumoDeBagagem > 0 ? "Resumo de bagagem em mais " + comResumoDeBagagem + ". " : "") +
            string.Join(" ", new[] { observacao, observacaoVoltas }
                    .Where(texto => texto.Length > 0));
        return comPreco + semVoos;
    }

    private static bool PodeRepetirGoogle(RespostaGoogle resposta)
    {
        switch (resposta.Estado)
        {
            case "google-indisponivel": case "erro-google": case "tempo-esgotado": case "conexao":
            case "formato": case "filtros-divergentes": case "navegador-indisponivel":
                return true;
            case "http": return resposta.Http >= 500;
            default: return false;
        }
    }


    private async Task<int> ExecutarAzul(List<Pesquisa> pares, CancellationToken cancelar)
    {
        var andamento = andamentos[0];
        andamento.Visible = andamento.Barra.Visible = true;
        andamento.Barra.Style = ProgressBarStyle.Continuous;
        andamento.Barra.Minimum = andamento.Barra.Value = 0;
        andamento.Barra.Maximum = pares.Count;

        var trechos = new Dictionary<Tuple<string, string, DateTime, int>, RespostaAzul>();
        var cotadas = new List<ViagemCotada>();
        int comResposta = 0, falhasSeguidas = 0;
        string aviso = "";
        // A Azul bloqueia o navegador embutido; a extensão consulta pelo navegador padrão.
        var consulta = new ConsultaAzul(pasta);
        andamento.Mensagem.Text = "Azul · Abrindo a consulta no navegador padrão…";
        try { Process.Start(new ProcessStartInfo(consulta.EnderecoInicial) { UseShellExecute = true }); }
        catch (Exception)
        {
            consulta.Dispose();
            andamento.Barra.Visible = false;
            andamento.Mensagem.Text = "Azul · Não foi possível abrir o navegador padrão.";
            return 0;
        }
        VoltarAoAppQuandoAssumir(consulta.Contato);
        Func<Pesquisa, bool, Task<RespostaAzul>> cotar = async (par, ida) =>
        {
            var trecho = ida ? new Pesquisa {
                Origem = par.Origem, Destino = par.Destino, Ida = par.Ida, Adultos = par.Adultos
            } : new Pesquisa {
                Origem = par.Destino, Destino = par.Origem, Ida = par.Volta.Value, Adultos = par.Adultos
            };
            var chave = Tuple.Create(trecho.Origem, trecho.Destino, trecho.Ida, trecho.Adultos);
            RespostaAzul cotacao;
            if (trechos.TryGetValue(chave, out cotacao)) return cotacao;

            string fase = ida ? "Ida" : "Volta";
            andamento.Mensagem.Text = "Azul · Consultando " + trecho.Origem + " → " + trecho.Destino + " em " +
                trecho.Ida.ToString("dd/MM", Brasil) + " · " + cotadas.Count + " pares com pontos";
            cotacao = await consulta.Buscar(trecho, cancelar);
            trechos.Add(chave, cotacao);
            Registrar(par, "Pontos Azul", fase, 1, cotacao.Estado, cotacao.Http);
            switch (cotacao.Estado)
            {
                case "acesso":
                    aviso = "A Azul pediu verificação de acesso. Use Ver na Azul para conferir no navegador.";
                    break;
                case "filtros-divergentes":
                    aviso = "A página da Azul mudou os filtros da consulta.";
                    break;
                case "extensao-ausente":
                    aviso = "A extensão Passagens não respondeu no navegador padrão. Instale ou recarregue a extensão " +
                        "pela pasta Extensao (veja o LEIA-ME) e pesquise de novo.";
                    break;
                case "extensao-parou":
                    aviso = "A extensão Passagens parou de responder. Pesquise de novo.";
                    break;
                case "aba-fechada":
                    aviso = "A janela da consulta da Azul foi fechada no navegador.";
                    break;
                case "erro-site":
                case "tempo-esgotado":
                case "sem-tarifa-legivel":
                    if (++falhasSeguidas >= 2)
                        aviso = "A Azul não disponibilizou preços legíveis em duas consultas seguidas.";
                    break;
                default:
                    falhasSeguidas = 0;
                    break;
            }
            return cotacao;
        };

        try
        {
            foreach (var par in pares)
            {
                cancelar.ThrowIfCancellationRequested();
                var ida = await cotar(par, true);
                if (aviso.Length > 0) break;
                if (ida.Estado == "sem-voos") comResposta++;
                if (ida.Tarifa != null)
                {
                    var volta = await cotar(par, false);
                    if (aviso.Length > 0) break;
                    if (volta.Estado == "sem-voos") comResposta++;
                    if (volta.Tarifa != null)
                    {
                        var chegada = par.Ida.AddDays(ida.Tarifa.DiasAteChegada)
                            .Add(TimeSpan.ParseExact(ida.Tarifa.Chegada, @"hh\:mm", Brasil));
                        var partida = par.Volta.Value.Add(TimeSpan.ParseExact(volta.Tarifa.Partida, @"hh\:mm", Brasil));
                        comResposta++;
                        if (chegada < partida)
                        {
                            cotadas.Add(new ViagemCotada {
                                Pesquisa = par, Ida = ida.Tarifa, Volta = volta.Tarifa,
                                Milhas = true, Estimada = true, Azul = true
                            });
                            MostrarMelhores(cotadas, true);
                        }
                    }
                }
                andamento.Barra.Value++;
            }
        }
        catch (OperationCanceledException) { aviso = "Busca interrompida."; }
        finally
        {
            andamento.Barra.Visible = false;
            consulta.Concluir();
        }

        andamento.Mensagem.Text = "Azul · " + cotadas.Count + " de " + pares.Count +
            " pares com preços em pontos. " + aviso;
        if (cotadas.Count == 0 && aviso.Length == 0)
            andamento.Mensagem.Text += "Confira a disponibilidade em Ver na Azul.";
        return comResposta;
    }

    // O navegador vem para a frente ao abrir a página local; quando a extensão assume
    // a consulta (numa janela minimizada), o app volta a ficar visível.
    private async void VoltarAoAppQuandoAssumir(Task contato)
    {
        try
        {
            await contato;
            // Deixa o navegador terminar de fechar a aba local antes de voltar.
            await Task.Delay(400);
        }
        catch (OperationCanceledException) { return; }
        if (IsDisposed || !Visible) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        // O Windows não deixa o app tomar o foco do navegador; ficar por cima por um instante
        // traz a janela para a frente mesmo assim.
        TopMost = true;
        TopMost = false;
        Activate();
    }

    private async Task<int> ExecutarModalidade(List<Pesquisa> pares, bool milhas, int duracao, CancellationToken cancelar)
    {
        int canal = milhas ? 1 : 0;
        var andamento = andamentos[canal];
        string nome = milhas ? "Milhas" : "Reais";
        andamento.Visible = true;
        andamento.Barra.Visible = prontos[canal];
        try
        {
            if (!prontos[canal])
            {
                andamento.Mensagem.Text = nome + " · O navegador dessa modalidade não iniciou.";
                return 0;
            }
            var resultado = await Consultar(pares, milhas, duracao, cancelar);
            andamento.Mensagem.Text = nome + " · " + resultado.Item1 + " de " + pares.Count +
                " pares consultados juntos. " + resultado.Item2;
            return resultado.Item1;
        }
        catch (OperationCanceledException)
        {
            andamento.Mensagem.Text = nome + " · Busca interrompida.";
            return 0;
        }
        catch (Exception)
        {
            andamento.Mensagem.Text = nome + " · A busca foi interrompida por um erro do navegador.";
            return 0;
        }
        finally
        {
            andamento.Barra.Visible = false;
            if (milhas) entrar.Enabled = prontos[1];
        }
    }

    private async Task<Tuple<int,string>> Consultar(List<Pesquisa> pares, bool milhas, int duracao, CancellationToken cancelar)
    {
        int canal = milhas ? 1 : 0;
        var consulta = consultas[canal];
        var progresso = andamentos[canal].Barra;
        var mensagem = andamentos[canal].Mensagem;
        var nome = milhas ? "Milhas" : "Reais";
        var observacao = "";
        var pendentes = new Dictionary<Pesquisa, string>();
        var cotadas = new List<ViagemCotada>();
        int semVoos = 0;
        int errosSite = 0;
        var ordenadas = pares.OrderBy(p => Math.Abs(p.Dias - duracao))
            .ThenBy(p => p.Ida).ThenBy(p => p.Volta).ToList();
        var triagem = new TriagemPorDia(ordenadas);

        Func<Pesquisa, string, int, Task<bool>> cotar = async (par, fase, tentativa) =>
        {
            if (cancelar.IsCancellationRequested) { observacao = "Busca interrompida."; return false; }
            ViagemCotada resultado;
            try { resultado = await consulta.CotarIdaEVolta(par, milhas, cancelar); }
            catch (OperationCanceledException) { observacao = "Busca interrompida."; return false; }

            string estado = resultado == null ? consulta.EstadoCotacao : "pronto";
            Registrar(par, nome, fase, tentativa, estado, consulta.Http);
            triagem.Registrar(par, resultado, resultado != null || estado == "sem-voos");
            if (resultado != null)
            {
                cotadas.Add(resultado);
                pendentes.Remove(par);
                MostrarMelhores(cotadas, milhas);
            }
            else if (estado == "sem-voos")
            {
                semVoos++;
                pendentes.Remove(par);
            }
            else pendentes[par] = estado;

            if (estado == "login" || estado == "acesso")
            {
                observacao = estado == "login"
                    ? "Entre na LATAM para consultar milhas."
                    : "A LATAM limitou o acesso" + (consulta.Http > 0 ? " (HTTP " + consulta.Http + ")." : ".");
                return false;
            }
            if (estado == "servidor" || estado == "erro-site")
            {
                errosSite++;
                try { await Task.Delay(errosSite % 3 == 0 ? 4000 : 650, cancelar); }
                catch (OperationCanceledException) { observacao = "Busca interrompida."; return false; }
            }
            else errosSite = 0;
            return true;
        };

        progresso.Style = ProgressBarStyle.Marquee;
        while (observacao.Length == 0 && !cancelar.IsCancellationRequested)
        {
            var par = triagem.ProximaAmostra();
            if (par == null) break;
            var fase = triagem.QuantasDatasSemPreco(par) == 2 ? "Duas datas novas" : "Uma data sem preço";
            mensagem.Text = nome + " · Lendo preços por data (" + triagem.DiasComPreco + "/" +
                triagem.TotalDias + " datas com preço) · " + DatasDoPar(par);
            if (!await cotar(par, fase, 1)) break;
        }

        var repetir = ordenadas.Where(p => pendentes.ContainsKey(p) && triagem.AindaFaltaPreco(p)).ToList();
        progresso.Value = 0;
        progresso.Maximum = Math.Max(1, repetir.Count);
        progresso.Style = ProgressBarStyle.Continuous;
        foreach (var par in repetir)
        {
            if (observacao.Length > 0 || cancelar.IsCancellationRequested) break;
            if (triagem.AindaFaltaPreco(par))
            {
                mensagem.Text = nome + " · Repetindo só datas sem preço · " + DatasDoPar(par);
                if (!await cotar(par, "Repetição de data sem preço", 2)) break;
            }
            progresso.Value++;
        }

        var estimadas = triagem.Combinar(milhas).ToList();
        MostrarMelhores(cotadas.Concat(estimadas), milhas);
        if (cancelar.IsCancellationRequested && observacao.Length == 0) observacao = "Busca interrompida.";
        observacao += " " + triagem.DiasComPreco + " de " + triagem.TotalDias + " datas de ida e volta com preço.";
        if (estimadas.Count > 0) observacao += " " + estimadas.Count + " combinação(ões) calculada(s) no app.";

        if (cotadas.Count > 0) observacao += " " + cotadas.Count + " cotação(ões) com os dois preços.";
        if (semVoos > 0) observacao += " " + semVoos + " par(es) sem voo apresentado.";
        if (pendentes.Count > 0)
        {
            var motivos = pendentes.Values.GroupBy(x => x).OrderByDescending(g => g.Count())
                .Select(g => g.Count() + " " + Descrever(g.Key));
            observacao += " " + pendentes.Count + " cotação(ões) pendente(s): " + string.Join(", ", motivos) + ".";
        }
        int naoConsultados = pares.Count - cotadas.Count - semVoos - pendentes.Count;
        if (naoConsultados > 0) observacao += " " + naoConsultados + " par(es) fora da consulta.";
        return Tuple.Create(cotadas.Count + semVoos, observacao.Trim());
    }

    private static string DatasDoPar(Pesquisa par)
    {
        return par.Ida.ToString("dd/MM", Brasil) + " a " + par.Volta.Value.ToString("dd/MM", Brasil);
    }

    private IEnumerable<ViagemCotada> ViagensExibidas()
    {
        return tabela.Rows.Cast<DataGridViewRow>().Select(linha => linha.Tag).OfType<ViagemCotada>();
    }

    private void MostrarMelhores(IEnumerable<ViagemCotada> cotadas, bool milhas)
    {
        var melhores = SelecionarMelhores(cotadas, (int)limiteResultados.Value);
        var outraModalidade = ViagensExibidas().Where(v => v.Milhas != milhas);
        AtualizarTabela(milhas ? outraModalidade.Concat(melhores) : melhores.Concat(outraModalidade));
    }

    private void AlternarOrdenacao(string coluna)
    {
        DefinirOrdenacao(coluna, colunaDeOrdenacao == coluna && sentidoDaOrdenacao == SortOrder.Ascending
            ? SortOrder.Descending : SortOrder.Ascending);
        AtualizarTabela(ViagensExibidas());
    }

    private void DefinirOrdenacao(string coluna, SortOrder sentido)
    {
        if (colunaDeOrdenacao != null)
            tabela.Columns[colunaDeOrdenacao].HeaderCell.SortGlyphDirection = SortOrder.None;
        colunaDeOrdenacao = coluna;
        sentidoDaOrdenacao = sentido;
        if (coluna != null) tabela.Columns[coluna].HeaderCell.SortGlyphDirection = sentido;
    }

    private int? ChaveDeOrdenacao(ViagemCotada viagem)
    {
        switch (colunaDeOrdenacao)
        {
            case "Dias": return viagem.Pesquisa.Dias;
            case "Ida": return viagem.IdaGoogle == null ? null : viagem.IdaGoogle.Minutos;
            case "Volta": return viagem.VoltaGoogle == null ? null : viagem.VoltaGoogle.Minutos;
            default: return null;
        }
    }

    private void AtualizarTabela(IEnumerable<ViagemCotada> viagens)
    {
        if (colunaDeOrdenacao != null)
        {
            // Valores ausentes ficam ao fim nas duas direções, inclusive enquanto a volta é conferida.
            var conhecidas = viagens.OrderBy(v => !ChaveDeOrdenacao(v).HasValue);
            viagens = sentidoDaOrdenacao == SortOrder.Descending
                ? conhecidas.ThenByDescending(ChaveDeOrdenacao)
                : conhecidas.ThenBy(ChaveDeOrdenacao);
        }
        var desejadas = viagens.ToList();
        if (ViagensExibidas().SequenceEqual(desejadas)) return;

        var escolhida = tabela.CurrentRow == null ? null : tabela.CurrentRow.Tag as ViagemCotada;
        tabela.SuspendLayout();
        try
        {
            tabela.Rows.Clear();
            foreach (var viagem in desejadas) Mostrar(viagem);
            var manter = tabela.Rows.Cast<DataGridViewRow>().FirstOrDefault(linha => ReferenceEquals(linha.Tag, escolhida));
            if (manter != null) tabela.CurrentCell = manter.Cells[0];
        }
        finally { tabela.ResumeLayout(); }
    }

    private static string Descrever(string estado)
    {
        switch (estado)
        {
            case "erro-site": return "com erro exibido pela LATAM";
            case "servidor": return "com erro de servidor";
            case "mudou": case "modo": return "com filtros diferentes na página";
            case "tempo-esgotado-ida": return "sem lista de ida legível a tempo";
            case "tempo-esgotado-volta": return "sem lista de volta legível a tempo";
            case "tarifa-ida-nao-abriu": return "sem acesso à seleção da tarifa de ida";
            case "resumo-da-ida-nao-identificado": case "resumo-da-ida-divergente": return "sem confirmação do preço da ida";
            default: return "sem tarifa legível";
        }
    }

    private void Registrar(Pesquisa p, string modalidade, string fase, int tentativa, string estado, int http)
    {
        diagnostico.Add(string.Join(";", modalidade, fase, p.Origem, p.Destino, p.DataIda, p.DataVolta,
            tentativa.ToString(CultureInfo.InvariantCulture), estado, http.ToString(CultureInfo.InvariantCulture)));
    }

    private void SalvarDiagnostico()
    {
        try
        {
            File.WriteAllLines(Path.Combine(pasta, "ultima_pesquisa.csv"),
                new[] { "modalidade;fase;origem;destino;ida;volta;tentativa;estado;http" }.Concat(diagnostico), Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static IEnumerable<ViagemCotada> Ordenar(IEnumerable<ViagemCotada> lista)
    {
        return lista.OrderBy(v => v.TotalMilhas).ThenBy(v => v.TotalReais)
            .ThenBy(v => v.Estimada)
            .ThenBy(v => v.Pesquisa.Ida).ThenBy(v => v.Pesquisa.Volta).ThenBy(v => v.Pesquisa.Destino);
    }

    private static IEnumerable<ViagemCotada> SelecionarMelhores(IEnumerable<ViagemCotada> viagens, int limite)
    {
        var porPar = new Dictionary<Pesquisa, int>();
        int escolhidas = 0;
        foreach (var viagem in Ordenar(viagens))
        {
            int quantidade;
            porPar.TryGetValue(viagem.Pesquisa, out quantidade);
            if (viagem.TotalGoogle.HasValue && quantidade >= ConsultaGoogle.MaximoOpcoesPorPar) continue;
            porPar[viagem.Pesquisa] = quantidade + 1;
            yield return viagem;
            if (++escolhidas == limite) yield break;
        }
    }

    private static string FormatarPontos(long pontos)
    {
        return pontos.ToString("N0", Brasil) + " pontos";
    }

    private void Mostrar(ViagemCotada viagem)
    {
        var busca = viagem.Pesquisa;
        bool vooGoogle = viagem.TotalGoogle.HasValue;
        object[] valores = { busca.Origem + " ↔ " + busca.Destino,
            vooGoogle ? DescreverVoo(busca.Ida, viagem.IdaGoogle) : DataComHora(busca.Ida, viagem.Ida.Partida),
            vooGoogle ? DescreverVoltaGoogle(viagem) : DataComHora(busca.Volta.Value, viagem.Volta.Partida),
            busca.Dias,
            vooGoogle ? "Incluído" : viagem.Azul ? FormatarPontos(viagem.Ida.Milhas) :
                TarifaTrecho.Formatar(viagem.Ida.Reais, viagem.Ida.Milhas),
            vooGoogle ? "Incluído" : viagem.Azul ? FormatarPontos(viagem.Volta.Milhas) :
                TarifaTrecho.Formatar(viagem.Volta.Reais, viagem.Volta.Milhas),
            viagem.Azul ? FormatarPontos(viagem.TotalMilhas) : TarifaTrecho.Formatar(viagem.TotalReais, viagem.TotalMilhas),
            vooGoogle ? (busca.Adultos == 1 ? "Google Voos" : "Google · " + busca.Adultos + " adultos") :
                viagem.Azul ? "Estimativa · Azul" : (viagem.Estimada ? "Estimativa" : "Na LATAM"),
            TextoBagagem(viagem.BagagemGoogle) };
        int linha = tabela.Rows.Add(valores);
        tabela.Rows[linha].Tag = viagem;
        if (tabela.CurrentRow == tabela.Rows[linha]) AtualizarBotaoCotacao();
        var linhaNova = tabela.Rows[linha];
        AtualizarCelulaBagagem(linhaNova, viagem.BagagemGoogle);
        if (vooGoogle) AtualizarVoltaGoogle(linhaNova, viagem);
        else linhaNova.Cells["Preço total"].ToolTipText = viagem.Azul ?
            "Soma das ofertas de ida e volta consultadas separadamente. Confira taxas e condições na Azul." +
                DicaDescontoAzul(viagem.Ida.MilhasSemDesconto + viagem.Volta.MilhasSemDesconto, viagem.TotalMilhas) :
            "Valores da LATAM por pessoa.";
        if (viagem.Azul)
        {
            linhaNova.Cells["Preço ida"].ToolTipText = DicaDescontoAzul(viagem.Ida.MilhasSemDesconto, viagem.Ida.Milhas).Trim();
            linhaNova.Cells["Preço volta"].ToolTipText = DicaDescontoAzul(viagem.Volta.MilhasSemDesconto, viagem.Volta.Milhas).Trim();
        }
    }

    // "Desconto ao titular" da Azul: a tabela usa o valor com desconto e mostra o cheio na dica.
    private static string DicaDescontoAzul(long cheio, long comDesconto)
    {
        return cheio <= comDesconto ? "" : " Preço cheio: " + FormatarPontos(cheio) +
            ". O desconto vale quando o titular da conta Azul Fidelidade está entre os viajantes.";
    }

    private Task<ResumoBagagemGoogle> BuscarBagagem(ViagemCotada viagem, CancellationToken cancelar)
    {
        return NavegadorGoogleDoCanal(0).BuscarBagagem(this, Path.Combine(pasta, "PerfilGoogle"), viagem, cancelar);
    }

    private void RegistrarBagagemGoogle(ViagemCotada viagem, ResumoBagagemGoogle resumo)
    {
        viagem.BagagemGoogle = resumo;
        if (resumo.Total.HasValue) viagem.TotalGoogle = resumo.Total;
        Registrar(viagem.Pesquisa, "Google Voos", "Bagagem", 1, resumo.Estado, resumo.Http);
        var linha = tabela.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => ReferenceEquals(r.Tag, viagem));
        if (linha == null) return;
        AtualizarCelulaBagagem(linha, resumo);
        AtualizarVoltaGoogle(linha, viagem);
    }

    private static string TextoBagagem(ResumoBagagemGoogle resumo)
    {
        if (resumo == null) return "– Bagagem de mão\n– Bagagem despachada";

        bool usarResumo = resumo.MostrarResumoDosVoos;
        var ida = usarResumo ? resumo.IdaDosVoos : resumo.Ida;
        var volta = usarResumo ? resumo.VoltaDosVoos : resumo.Volta;
        return (usarResumo ? "ⓘ Resumo dos voos\n" : "") +
            SimboloBagagem(ida.Mao, volta.Mao) + " Bagagem de mão\n" +
            SimboloBagagem(ida.Despachada, volta.Despachada) + " Bagagem despachada";
    }

    private static string SimboloBagagem(bool? ida, bool? volta)
    {
        if (!ida.HasValue || !volta.HasValue) return "–";
        if (ida != volta) return "↔";
        return ida.Value ? "✓" : "×";
    }

    private static string InformarFranquia(bool? incluida)
    {
        return !incluida.HasValue ? "sem informação" : incluida.Value ? "incluída" : "fora da tarifa";
    }

    private static void AtualizarCelulaBagagem(DataGridViewRow linha, ResumoBagagemGoogle resumo)
    {
        var celula = linha.Cells["Bagagem incluída"];
        celula.Value = TextoBagagem(resumo);
        celula.ToolTipText = DetalharBagagem(resumo);
    }

    private static string DetalharBagagem(ResumoBagagemGoogle resumo)
    {
        if (resumo == null) return "Sem informação de bagagem para o preço exibido.";
        string aviso = string.IsNullOrWhiteSpace(resumo.AvisoDoGoogle) ? "" : "\n" + resumo.AvisoDoGoogle;
        if (resumo.Estado == "pronto")
        {
            string tarifa = string.IsNullOrWhiteSpace(resumo.NomeOferta) ? "" : "Tarifa " + resumo.NomeOferta + "\n";
            return tarifa + DescreverFranquia(resumo.Ida, resumo.Volta) + aviso;
        }
        string pendencia = !string.IsNullOrWhiteSpace(resumo.Fornecedor)
            ? "Franquia sem confirmação para a oferta de " + resumo.Fornecedor + " pelo preço exibido."
            : "Sem confirmação de bagagem para o preço exibido.";
        if (!resumo.MostrarResumoDosVoos) return pendencia + aviso;
        return "Resumo dos voos no Google Voos\n" + DescreverFranquia(resumo.IdaDosVoos, resumo.VoltaDosVoos) +
            aviso + "\n" + pendencia;
    }

    private static string DescreverFranquia(FranquiaGoogle ida, FranquiaGoogle volta)
    {
        return "Ida · Mão: " + InformarFranquia(ida.Mao) +
            " · Despachada: " + InformarFranquia(ida.Despachada) + "\n" +
            "Volta · Mão: " + InformarFranquia(volta.Mao) +
            " · Despachada: " + InformarFranquia(volta.Despachada);
    }

    private void PintarBagagem(object sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != tabela.Columns["Bagagem incluída"].Index) return;
        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        var itens = Convert.ToString(e.FormattedValue).Split('\n');
        int altura = TextRenderer.MeasureText("Mg", e.CellStyle.Font).Height;
        int topo = e.CellBounds.Top + Math.Max(0, (e.CellBounds.Height - itens.Length * altura) / 2);
        var fonte = e.CellStyle.Font;
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        foreach (string item in itens)
        {
            if (item.Length < 3) continue;
            Color cor = item[0] == '✓' ? EstiloPassagens.Verde : item[0] == '×' ? EstiloPassagens.Vermelho : item[0] == '↔' ? EstiloPassagens.Destaque : EstiloPassagens.Secundario;
            TextRenderer.DrawText(e.Graphics, item.Substring(0, 1), fonte,
                new Rectangle(e.CellBounds.Left + 7, topo, 16, altura), cor, flags);
            TextRenderer.DrawText(e.Graphics, item.Substring(2), fonte,
                new Rectangle(e.CellBounds.Left + 23, topo, e.CellBounds.Width - 27, altura),
                item[0] == 'ⓘ' ? EstiloPassagens.Secundario : EstiloPassagens.Texto, flags);
            topo += altura;
        }
        e.Handled = true;
    }

    private static string DataComHora(DateTime dia, string hora)
    {
        return dia.ToString("dd/MM", Brasil) + (string.IsNullOrEmpty(hora) ? "" : " · " + hora);
    }

    private static string DescreverVoo(DateTime data, VooGoogle voo)
    {
        if (voo == null) return DataComHora(data, null);
        string escalas = voo.Escalas == 0 ? "Direto" : voo.Escalas == 1 ? "1 escala" :
            voo.Escalas.HasValue ? voo.Escalas.Value + " escalas" : null;
        string dados = string.Join(" · ", new[] { escalas, FormatarTempo(voo.Minutos) }
            .Where(item => !string.IsNullOrEmpty(item)));
        return string.Join("\n", new[] { DataComHora(data, voo.Partida), voo.Companhias, dados }
            .Where(item => !string.IsNullOrEmpty(item)));
    }

    private static string FormatarTempo(int? minutos)
    {
        if (!minutos.HasValue) return null;
        return (minutos.Value / 60) + "h " + (minutos.Value % 60).ToString("00", Brasil) + "min";
    }

    private static string DescreverVoltaGoogle(ViagemCotada viagem)
    {
        return DescreverVoo(viagem.Pesquisa.Volta.Value, viagem.VoltaGoogle) +
            (viagem.VoltaGoogle == null ? "\nA confirmar" : "");
    }

    private static bool PodeConsultarVolta(ViagemCotada viagem)
    {
        return viagem != null && viagem.TotalGoogle.HasValue && viagem.IdaGoogle != null &&
            viagem.IdaGoogle.PodeDetalhar && viagem.VoltaGoogle == null;
    }

    private static bool PodeConsultarBagagem(ViagemCotada viagem)
    {
        return viagem.VoltaGoogle != null && viagem.VoltaGoogle.PodeDetalhar && viagem.BagagemGoogle == null;
    }

    private static void AtualizarVoltaGoogle(DataGridViewRow linha, ViagemCotada viagem)
    {
        linha.Cells["Volta"].Value = DescreverVoltaGoogle(viagem);
        linha.Cells["Volta"].ToolTipText = PodeConsultarVolta(viagem)
            ? "O app busca a volta que combina com esta ida. Use Detalhar volta para repetir a consulta."
            : "";
        linha.Cells["Preço total"].Value = TarifaTrecho.Formatar(viagem.TotalReais, 0);
        var resumo = viagem.BagagemGoogle;
        var cotacao = linha.Cells["Cotação"];
        if (resumo != null && resumo.ReservaDireta)
        {
            cotacao.Value = resumo.Fornecedor;
            cotacao.ToolTipText = "Oferta direta da companhia aérea no Google Voos.";
            linha.Cells["Preço total"].ToolTipText = "Preço total da oferta direta de " + resumo.Fornecedor +
                " no Google Voos, para todos os passageiros.";
            return;
        }
        if (resumo != null) cotacao.ToolTipText = "Oferta direta de companhia aérea sem preço confirmado no Google Voos.";
        linha.Cells["Preço total"].ToolTipText = resumo != null && resumo.Total.HasValue
            ? "Menor preço total encontrado no resumo do Google Voos."
            : resumo != null && resumo.PrecoOcultado
                ? "Valor da busca. O Google ocultou o preço no resumo dos voos selecionados."
                : viagem.VoltaGoogle != null
                    ? "Total da combinação de ida e volta para todos os passageiros."
                    : "Total anunciado pelo Google antes da confirmação da volta.";
    }

    private async Task<RespostaGoogle> ConsultarVoltaGoogle(ViagemCotada viagem, CancellationToken cancelar,
        Func<Pesquisa, CancellationToken, VooGoogle, Task<RespostaGoogle>> consultar)
    {
        var resposta = await consultar(viagem.Pesquisa, cancelar, viagem.IdaGoogle);
        cancelar.ThrowIfCancellationRequested();
        RegistrarVoltaGoogle(viagem, resposta, 1);
        if (PodeRepetirGoogle(resposta))
        {
            await Task.Delay(900, cancelar);
            resposta = await consultar(viagem.Pesquisa, cancelar, viagem.IdaGoogle);
            cancelar.ThrowIfCancellationRequested();
            RegistrarVoltaGoogle(viagem, resposta, 2);
        }
        return resposta;
    }

    private void RegistrarVoltaGoogle(ViagemCotada viagem, RespostaGoogle resposta, int tentativa)
    {
        Registrar(viagem.Pesquisa, "Google Voos", resposta.ViaNavegador ? "Volta no navegador integrado" : "Detalhar volta",
            tentativa, resposta.Diagnostico, resposta.Http);
        var voltas = resposta.Cotacoes().Where(v => v.Voo != null).ToArray();
        if (voltas.Length == 0) return;

        viagem.TotalGoogle = voltas[0].Total;
        viagem.VoltaGoogle = voltas[0].Voo;
        cotacoesGoogle.AddRange(voltas.Skip(1).Select(opcao => new ViagemCotada {
            Pesquisa = viagem.Pesquisa, IdaGoogle = viagem.IdaGoogle, VoltaGoogle = opcao.Voo, TotalGoogle = opcao.Total
        }));
        var linha = tabela.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => ReferenceEquals(r.Tag, viagem));
        if (linha != null) AtualizarVoltaGoogle(linha, viagem);
    }

    private void AtualizarBotaoCotacao()
    {
        var linha = tabela.CurrentRow;
        var viagem = linha == null ? null : linha.Tag as ViagemCotada;
        bool google = viagem != null && viagem.TotalGoogle.HasValue;
        bool abrirPesquisaGoogle = viagem == null && googleParaAbrir != null;
        bool abrirPesquisaAzul = viagem == null && azulParaAbrir != null;
        // Antes da primeira busca, o rótulo acompanha a tarifa escolhida.
        bool azul = viagem != null ? viagem.Azul :
            abrirPesquisaAzul || (!abrirPesquisaGoogle && modo.SelectedIndex == ModalidadeAzul);
        abrir.Enabled = viagem != null || abrirPesquisaGoogle || abrirPesquisaAzul;
        abrir.Text = azul ? "Ver na Azul" : google || abrirPesquisaGoogle ? "Ver no Google Voos" : "Ver datas na LATAM";
        detalharVolta.Visible = PodeConsultarVolta(viagem);
        detalharVolta.Enabled = detalharVolta.Visible && operacao == null;
        limiteResultados.Enabled = inverter.Enabled = operacao == null;
        AtualizarFiltroEscalas();
    }

    private async Task DetalharVolta()
    {
        var linha = tabela.CurrentRow;
        var viagem = linha == null ? null : linha.Tag as ViagemCotada;
        if (operacao != null || !PodeConsultarVolta(viagem)) return;

        operacao = new CancellationTokenSource();
        buscar.Enabled = false;
        parar.Enabled = true;
        AtualizarBotaoCotacao();
        situacao.Text = "Buscando o voo de volta de " + DatasDoPar(viagem.Pesquisa) + " no Google Voos…";
        try
        {
            var resposta = await ConsultarVoltaGoogle(viagem, operacao.Token, (par, token, ida) => BuscarGoogle(par, token, ida));
            if (viagem.VoltaGoogle != null)
            {
                MostrarMelhores(cotacoesGoogle, false);
                if (PodeConsultarBagagem(viagem))
                {
                    situacao.Text = "Volta confirmada. Conferindo a bagagem da viagem…";
                    var resumo = await BuscarBagagem(viagem, operacao.Token);
                    RegistrarBagagemGoogle(viagem, resumo);
                    MostrarMelhores(cotacoesGoogle, false);
                }
                situacao.Text = "Volta confirmada e preço total atualizado.";
            }
            else if (resposta.Estado == "acesso")
                situacao.Text = "O Google pediu verificação de acesso. Confira no navegador.";
            else if (resposta.Estado == "google-indisponivel" || resposta.Estado == "erro-google")
                situacao.Text = "O Google Voos retornou um erro do serviço ao consultar a volta.";
            else
                situacao.Text = "O Google não retornou a volta dessa tarifa. Confira no navegador.";
        }
        catch (OperationCanceledException) { situacao.Text = "Consulta da volta interrompida."; }
        catch (Exception) { situacao.Text = "Não foi possível carregar a volta. Confira no Google Voos."; }
        finally
        {
            SalvarDiagnostico();
            operacao.Dispose();
            operacao = null;
            buscar.Enabled = true;
            parar.Enabled = false;
            AtualizarBotaoCotacao();
        }
    }

    private void AbrirSelecionada()
    {
        var viagem = tabela.CurrentRow == null ? null : tabela.CurrentRow.Tag as ViagemCotada;
        if (viagem == null && googleParaAbrir == null && azulParaAbrir == null) return;
        string endereco = viagem == null
            ? (azulParaAbrir != null ? ConsultaAzul.Endereco(azulParaAbrir) : ConsultaGoogle.Endereco(googleParaAbrir))
            : viagem.Azul ? ConsultaAzul.Endereco(viagem.Pesquisa) :
            viagem.TotalGoogle.HasValue ?
                ConsultaGoogle.Endereco(viagem.Pesquisa, viagem.IdaGoogle != null && viagem.IdaGoogle.PodeDetalhar ? viagem.IdaGoogle : null,
                    viagem.VoltaGoogle != null && viagem.VoltaGoogle.PodeDetalhar ? viagem.VoltaGoogle : null) :
                viagem.Pesquisa.Endereco(viagem.Milhas);
        try { Process.Start(new ProcessStartInfo(endereco) { UseShellExecute = true }); }
        catch { situacao.Text = "Não foi possível abrir a cotação no navegador padrão."; }
    }

    private async Task Verificar()
    {
        var par = new Pesquisa { Origem = "GRU", Destino = "CPT", Ida = new DateTime(2027, 6, 2),
            Volta = new DateTime(2027, 6, 13), Adultos = 1 };
        var amostra = new List<Pesquisa> { par };
        if (teste)
        {
            foreach (int dia in new[] { 3, 4 })
                amostra.Add(new Pesquisa { Origem = "GRU", Destino = "CPT", Ida = new DateTime(2027, 6, dia),
                    Volta = par.Volta, Adultos = 1 });
        }
        var amostraMilhas = new List<Pesquisa> { par };
        if (teste)
        {
            amostraMilhas = (from ida in new[] { 2, 3 }
                 from volta in new[] { 13, 16 }
                 select new Pesquisa { Origem = "GRU", Destino = "CPT", Adultos = 1,
                     Ida = new DateTime(2027, 6, ida), Volta = new DateTime(2027, 6, volta) }).ToList();
        }
        var dinheiro = Consultar(amostra, false, 15, CancellationToken.None);
        var pontos = Consultar(amostraMilhas, true, 15, CancellationToken.None);
        bool emParalelo = !dinheiro.IsCompleted && !pontos.IsCompleted;
        await Task.WhenAll(dinheiro, pontos);
        var resultado = await dinheiro;
        var rMilhas = await pontos;
        if (testeSite)
        {
            SalvarDiagnostico();
            TerminarTeste(emParalelo, "Reais sem login: " + resultado.Item1 + " | " + resultado.Item2 +
                "\nMilhas sem login de teste: " + rMilhas.Item1 + " | " + rMilhas.Item2 +
                "\nLinhas: " + string.Join(", ", tabela.Rows.Cast<DataGridViewRow>()
                    .Select(row => row.Cells[6].Value + " / " + row.Cells[7].Value)));
            return;
        }

        // Este teste usa apenas perfis descartáveis e um cookie fictício.
        const string dominio = "https://www.latamairlines.com";
        const string marca = "passagens_teste_sessao";
        var cookiesMilhas = sites[1].Navegador.CoreWebView2.CookieManager;
        cookiesMilhas.AddOrUpdateCookie(cookiesMilhas.CreateCookie(marca, "simulado", "www.latamairlines.com", "/"));
        var cookieNoPerfilMilhas = (await cookiesMilhas.GetCookiesAsync(dominio)).Any(item => item.Name == marca);
        var cookieNoPerfilReais = (await sites[0].Navegador.CoreWebView2.CookieManager.GetCookiesAsync(dominio))
            .Any(item => item.Name == marca);
        var semLogin = consultas[1].Buscar(new Pesquisa {
            Origem = "CGB", Destino = "SDU", Ida = par.Ida, Adultos = 1
        }, true, CancellationToken.None);
        var anonima = consultas[0].Buscar(new Pesquisa {
            Origem = "CGB", Destino = "GIG", Ida = par.Ida, Adultos = 1
        }, false, CancellationToken.None);
        await Task.WhenAll(semLogin, anonima);
        bool sessoesSeparadas = cookieNoPerfilMilhas && !cookieNoPerfilReais &&
            sites[0].Navegador.CoreWebView2.Profile.IsInPrivateModeEnabled &&
            !sites[1].Navegador.CoreWebView2.Profile.IsInPrivateModeEnabled;
        bool independencia = (await semLogin).estado == "login" && (await anonima).estado == "pronto";
        var pendente = await consultas[0].CotarIdaEVolta(new Pesquisa {
            Origem = "GRU", Destino = "CPT", Ida = new DateTime(2027, 6, 18),
            Volta = new DateTime(2027, 6, 29), Adultos = 1
        }, false, CancellationToken.None);
        bool semResumoFicaPendente = pendente == null && consultas[0].EstadoCotacao == "resumo-da-ida-nao-identificado";
        var janeiro = PlanejarViagens.Datas(new DateTime(2027, 1, 1), new DateTime(2027, 1, 31), 15, 3, new DateTime(2026, 12, 1));
        var entreMeses = PlanejarViagens.Datas(new DateTime(2027, 5, 25), new DateTime(2027, 6, 10), 9, 0, new DateTime(2026, 12, 1));
        bool cruzaMes = entreMeses.Count == 9 && entreMeses.Any(p => p.Ida.Month == 5 && p.Volta.Month == 6) &&
            entreMeses.All(p => p.Volta <= new DateTime(2027, 6, 10));
        var exemplo = PlanejarViagens.Datas(new DateTime(2027, 1, 1), new DateTime(2027, 1, 15), 10, 0, new DateTime(2026, 12, 1));
        bool datasInclusivas = exemplo.Count == 6 && exemplo.All(p => p.Dias == 10) &&
            exemplo.First().Ida.Day == 1 && exemplo.First().Volta.Day == 10 &&
            exemplo.Last().Ida.Day == 6 && exemplo.Last().Volta.Day == 15;
        var junho = ParesSimulados(6, 30, 12, 3);
        var triagemJunho = new TriagemPorDia(junho);
        int amostrasJunho = 0;
        for (var candidato = triagemJunho.ProximaAmostra(); candidato != null; candidato = triagemJunho.ProximaAmostra())
        {
            triagemJunho.Registrar(candidato, PrecoSimulado(candidato), true);
            amostrasJunho++;
        }
        bool reduzConsultas = triagemJunho.DiasComPreco == triagemJunho.TotalDias && amostrasJunho < junho.Count / 2 &&
            triagemJunho.Combinar(false).Count() + amostrasJunho == junho.Count;
        var outubro = ParesSimulados(10, 10, 5, 1);
        var triagemOutubro = new TriagemPorDia(outubro);
        var consultasOutubro = new List<Pesquisa>();
        bool todasDatasNovas = true;
        for (var p = triagemOutubro.ProximaAmostra(); p != null; p = triagemOutubro.ProximaAmostra())
        {
            todasDatasNovas &= triagemOutubro.QuantasDatasSemPreco(p) == 2;
            consultasOutubro.Add(p);
            triagemOutubro.Registrar(p, PrecoSimulado(p), true);
        }
        bool cobriuOutubroSemRepetir = todasDatasNovas && consultasOutubro.Count == 7 &&
            outubro.Count == 18 && triagemOutubro.DiasComPreco == 14 &&
            consultasOutubro.Min(p => p.Volta.Value.Day) == 4 &&
            consultasOutubro.Max(p => p.Ida.Day) == 7 &&
            triagemOutubro.Combinar(false).Count() == 11;
        var triagemComAncora = new TriagemPorDia(outubro);
        var primeira = outubro.Single(p => p.Ida.Day == 1 && p.Volta.Value.Day == 6);
        var cotacaoOriginal = PrecoSimulado(primeira);
        triagemComAncora.Registrar(primeira, cotacaoOriginal, true);
        bool usouAncoraQuandoNecessario = false;
        bool consultouParJaConhecido = false;
        for (var p = triagemComAncora.ProximaAmostra(); p != null; p = triagemComAncora.ProximaAmostra())
        {
            int novas = triagemComAncora.QuantasDatasSemPreco(p);
            usouAncoraQuandoNecessario |= p.Ida.Day == 1 && p.Volta.Value.Day == 4 && novas == 1;
            consultouParJaConhecido |= novas == 0;
            var cotacao = PrecoSimulado(p);
            if (p.Ida.Day == 1) cotacao.Ida.Reais = 100;
            triagemComAncora.Registrar(p, cotacao, true);
        }
        bool preservouPrimeiroPreco = usouAncoraQuandoNecessario && !consultouParJaConhecido &&
            triagemComAncora.DiasComPreco == 14 && triagemComAncora.Combinar(false).Any(v =>
                v.Pesquisa.Ida.Day == 1 && v.Pesquisa.Volta.Value.Day == 5 && v.Ida.Reais == cotacaoOriginal.Ida.Reais);
        var precosNaTabela = tabela.Rows.Cast<DataGridViewRow>().Select(row => (ViagemCotada)row.Tag).ToList();
        var cabo = precosNaTabela
            .FirstOrDefault(v => !v.Milhas && v.Pesquisa.Ida == par.Ida);
        bool precoConjunto = cabo != null && cabo.Ida.Reais == 1814.65m && cabo.Volta.Reais == 1995.07m && cabo.TotalReais == 3809.72m;
        bool combinouLocalmente = rMilhas.Item1 == 2 && diagnostico.Count(linha => linha.StartsWith("Milhas;", StringComparison.Ordinal)) == 2 &&
            precosNaTabela.Count(v => v.Milhas && v.Estimada) == 2 && precosNaTabela.Count(v => v.Milhas) == 4;
        var googleSimulado = new ViagemCotada {
            Pesquisa = par, TotalGoogle = 1499,
            IdaGoogle = new VooGoogle { Partida = "16:20", Companhias = "LATAM", Escalas = 0, Minutos = 245 },
            VoltaGoogle = new VooGoogle { Partida = "09:55", Companhias = "Gol", Escalas = 1, Minutos = 310 }
        };
        MostrarMelhores(new[] { googleSimulado }, false);
        var linhaGoogle = tabela.Rows.Cast<DataGridViewRow>().Single(linha => ReferenceEquals(linha.Tag, googleSimulado));
        tabela.CurrentCell = linhaGoogle.Cells[0];
        bool googleNaTabela = linhaGoogle.Cells["Ida"].Value.ToString().Contains("LATAM\nDireto · 4h 05min") &&
            linhaGoogle.Cells["Volta"].Value.ToString().Contains("Gol\n1 escala · 5h 10min") &&
            !tabela.Columns.Contains("Tempo total") &&
            linhaGoogle.Cells[4].Value.ToString() == "Incluído" && linhaGoogle.Cells[5].Value.ToString() == "Incluído" &&
            linhaGoogle.Cells[6].Value.ToString() == "R$ 1.499,00" && abrir.Text == "Ver no Google Voos" &&
            tabela.Rows.Cast<DataGridViewRow>().Count(linha => ((ViagemCotada)linha.Tag).Milhas) == 4;
        string resumoDaLinhaGoogle = linhaGoogle.Cells[1].Value + " | " + linhaGoogle.Cells[4].Value +
            " | " + linhaGoogle.Cells[5].Value + " | " + abrir.Text;
        // O link continua disponível quando o serviço não entrega cotações.
        tabela.CurrentCell = null;
        googleParaAbrir = par;
        AtualizarBotaoCotacao();
        bool googleSemCotacao = abrir.Enabled && abrir.Text == "Ver no Google Voos";
        var erroDoServico = ConsultaGoogle.Ler(
            "<script>AF_initDataCallback({key: 'ds:1', hash: '1', data:[13,null,[]],errorHasStatus: true,});</script>" +
            "<script>AF_initDataCallback({key: 'ds:2', hash: '2', data:[[]], sideChannel: {}});</script>",
            par, 200);
        bool googleIdentificouErro = erroDoServico.Diagnostico == "google-indisponivel-13" &&
            !erroDoServico.Total.HasValue;

        var amostraFalhaGoogle = ParesSimulados(10, 10, 5, 1).Take(5).ToList();
        var tentativasGoogle = new List<Pesquisa>();
        await ExecutarGoogle(amostraFalhaGoogle, CancellationToken.None, (pesquisa, token, ida) =>
        {
            tentativasGoogle.Add(pesquisa);
            return Task.FromResult(new RespostaGoogle { Estado = "google-indisponivel", CodigoGoogle = 13, Http = 200 });
        });
        bool novaTentativaGoogle = tentativasGoogle.SequenceEqual(amostraFalhaGoogle.Concat(amostraFalhaGoogle));

        var paresDoGoogle = ParesSimulados(10, 10, 5, 1).Take(12).ToList();
        var voltasPedidas = new List<Pesquisa>();
        var vooSimulado = new VooGoogle {
            Partida = "16:20", Companhias = "Gol", Escalas = 0, Minutos = 245,
            Segmentos = new[] { new SegmentoGoogle {
                Origem = "GRU", Destino = "CPT", Data = "2027-10-01", Companhia = "G3", Numero = "1234"
            } }
        };
        await ExecutarGoogle(paresDoGoogle, CancellationToken.None, (pesquisa, token, ida) =>
        {
            int preco = 1000 + paresDoGoogle.IndexOf(pesquisa);
            if (ida != null) voltasPedidas.Add(pesquisa);
            return Task.FromResult(new RespostaGoogle {
                Estado = "pronto", Http = 200, Voo = vooSimulado,
                Total = ida != null && ReferenceEquals(pesquisa, paresDoGoogle[0]) ? preco + 100 : preco
            });
        });
        var resultadosDoGoogle = tabela.Rows.Cast<DataGridViewRow>().Select(linha => (ViagemCotada)linha.Tag)
            .Where(viagem => viagem.TotalGoogle.HasValue).ToList();
        bool autoVoltaGoogle = voltasPedidas.SequenceEqual(paresDoGoogle.Take(11)) &&
            resultadosDoGoogle.Select(v => v.Pesquisa).SequenceEqual(paresDoGoogle.Skip(1).Take(10)) &&
            resultadosDoGoogle.All(v => v.VoltaGoogle == vooSimulado) &&
            cotacoesGoogle.Single(v => v.Pesquisa == paresDoGoogle[0]).TotalGoogle == 1100;

        Size = MinimumSize;
        PerformLayout();
        var area = RectangleToScreen(ClientRectangle);
        var foraDaJanela = new Control[] { origem, inverter, destino, deData, ateData, dias, flex, adultos,
                limiteResultados, escalas, modo, buscar, parar, detalharVolta, abrir, tabela }
            .Where(c => !area.Contains(c.RectangleToScreen(c.ClientRectangle))).ToList();
        int larguraColunas = tabela.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.Width);
        bool janelaCabe = foraDaJanela.Count == 0 && larguraColunas <= tabela.ClientSize.Width &&
            new[] { buscar, parar, abrir }.All(b => !b.Bounds.IsEmpty && b.Bottom <= b.Parent.ClientSize.Height &&
                b.RectangleToScreen(b.ClientRectangle).Bottom <= b.Parent.Parent.Parent.RectangleToScreen(
                    b.Parent.Parent.Parent.ClientRectangle).Bottom);

        int voltasAposBloqueio = 0;
        await ExecutarGoogle(paresDoGoogle, CancellationToken.None, (pesquisa, token, ida) =>
        {
            if (ida != null) voltasAposBloqueio++;
            return Task.FromResult(pesquisa == paresDoGoogle[0]
                ? new RespostaGoogle { Estado = "pronto", Http = 200, Voo = vooSimulado, Total = 1000 }
                : new RespostaGoogle { Estado = "acesso", Http = 429 });
        });

        var periodoBari = PlanejarViagens.Datas(new DateTime(2027, 8, 20), new DateTime(2027, 9, 25), 15, 3,
            new DateTime(2026, 11, 30));
        var paresComFalhas = periodoBari.Select(p => new Pesquisa {
            Origem = "GRU", Destino = "BRI", Ida = p.Ida, Volta = p.Volta, Adultos = 1
        }).ToList();
        var comErro = new HashSet<Pesquisa>(paresComFalhas.Skip(12).Take(4));
        var pedidosBari = new List<Pesquisa>();
        int voltasAposFalhas = 0;
        int precosDeBari = await ExecutarGoogle(paresComFalhas, CancellationToken.None, (pesquisa, token, ida) =>
        {
            if (ida != null) voltasAposFalhas++;
            else pedidosBari.Add(pesquisa);
            return Task.FromResult(!comErro.Contains(pesquisa)
                ? new RespostaGoogle { Estado = "pronto", Http = 200, Voo = vooSimulado, Total = 1000 }
                : new RespostaGoogle { Estado = "google-indisponivel", CodigoGoogle = 13, Http = 200 });
        });
        bool completouLoteAposFalhas = paresComFalhas.Count == 161 && precosDeBari == 157 &&
            pedidosBari.SequenceEqual(paresComFalhas.Concat(paresComFalhas.Where(comErro.Contains))) &&
            voltasAposFalhas == 10;

        const string inicioResumo = "Resumo do itinerário\n";
        const string voosSelecionados = "Voos selecionados\n";
        var resumoComBagagem = ConsultaGoogle.LerBagagem(inicioResumo + "R$\u00a0754\nMenor preço total\n" +
            voosSelecionados + "VOO DE IDA\n1 bagagem de mão incluída\nUma bagagem despachada cobrada à parte\n" +
            "VOO DE VOLTA\n1 bagagem de mão incluída\n1 bagagem despachada incluída");
        var resumoSemDados = ConsultaGoogle.LerBagagem(inicioResumo + "R$ 805\nMenor preço total\n" +
            voosSelecionados + "Sujeito a tarifas de bagagem");
        var resumoPrecoOculto = ConsultaGoogle.LerBagagem(inicioResumo + voosSelecionados +
            "1 bagagem de mão incluída\nUma bagagem despachada cobrada à parte\n" +
            "Opções de reserva\nO preço foi ocultado porque pode estar incorreto");
        bool bagagemCorreta = resumoComBagagem.FranquiaCompleta && resumoComBagagem.Total == 754m &&
            resumoComBagagem.Ida.Mao == true && resumoComBagagem.Volta.Mao == true &&
            resumoComBagagem.Ida.Despachada == false && resumoComBagagem.Volta.Despachada == true &&
            TextoBagagem(resumoComBagagem) == "✓ Bagagem de mão\n↔ Bagagem despachada" &&
            !resumoSemDados.Ida.TemDados && !resumoSemDados.Volta.TemDados && resumoSemDados.Total == 805m &&
            resumoPrecoOculto.FranquiaCompleta && resumoPrecoOculto.Ida.Mao == true &&
            resumoPrecoOculto.Volta.Despachada == false && resumoPrecoOculto.PrecoOcultado && !resumoPrecoOculto.Total.HasValue;

        string paginaComTarifas = inicioResumo + "R$ 8.317\nMenor preço total\n" +
            voosSelecionados + "Opções de reserva";
        var economica = new OfertaBagagemGoogle { Nome = "Tarifa econômica", Preco = "8.317",
            Texto = "1 bagagem de mão incluída\n1 bagagem despachada incluída" };
        var superior = new OfertaBagagemGoogle { Nome = "Tarifa flexível", Preco = "8.871",
            Texto = "1 bagagem de mão incluída\nDuas bagagens despachadas grátis" };
        var semDespacho = new OfertaBagagemGoogle { Nome = "Tarifa básica", Preco = "8.317,00",
            Texto = "1 bagagem de mão incluída\nUma bagagem despachada cobrada à parte" };
        var tarifaCerta = ConsultaGoogle.LerBagagem(paginaComTarifas, new[] { superior, economica }, 8050m);
        var tarifaSemDespacho = ConsultaGoogle.LerBagagem(paginaComTarifas, new[] { superior, semDespacho });
        var semOfertaDessePreco = ConsultaGoogle.LerBagagem(paginaComTarifas, new[] { superior });
        var duasOfertasIncompletas = ConsultaGoogle.LerBagagem(paginaComTarifas, new[] {
            new OfertaBagagemGoogle { Nome = "Essencial", Preco = "8.317", Texto = "1 bagagem de mão incluída" },
            new OfertaBagagemGoogle { Nome = "Clássica", Preco = "8.317", Texto = "1 bagagem despachada incluída" }
        });
        string paginaComAviso = inicioResumo + "R$ 6.059\nMenor preço total\n" + voosSelecionados +
            "1 bagagem de mão incluída\nUma bagagem despachada cobrada à parte\n" +
            "Não há informações sobre a tarifa de bagagem para reservas com Flightnetwork ou Gotogate\n" +
            "Opções de reserva\nReserve com a Decolar\nR$ 6.982\nContinuar\n";
        var ofertaBarataOculta = ConsultaGoogle.LerBagagem(paginaComAviso);
        var ofertaExcluida = ConsultaGoogle.LerBagagem(paginaComAviso +
            "Reserve com a Gotogate\nR$\u00a06.059\nContinuar\n");
        var ofertaComFranquia = ConsultaGoogle.LerBagagem(paginaComAviso +
            "Reserve com a Gotogate\nR$ 6.059\nContinuar\n" +
            "Reserve com a ITACompanhia aérea\nR$ 6.465\nContinuar\n" +
            "Reserve com a SWISS\nCompanhia aérea\nR$ 6.089\nContinuar\n" +
            "Reserve com a LufthansaCompanhia aérea\nR$ 6.089\nContinuar\n");
        RegistrarBagagemGoogle(googleSimulado, ofertaComFranquia);
        MostrarMelhores(new[] { googleSimulado }, false);
        linhaGoogle = tabela.Rows.Cast<DataGridViewRow>().Single(linha => ReferenceEquals(linha.Tag, googleSimulado));
        bool precoDireto = ofertaComFranquia.ReservaDireta && ofertaComFranquia.Total == 6089m &&
            ofertaComFranquia.Fornecedor == "SWISS" && ofertaComFranquia.Ida.Mao == true &&
            ofertaComFranquia.Volta.Despachada == false && googleSimulado.TotalReais == 6089m &&
            linhaGoogle.Cells["Preço total"].Value.ToString() == "R$ 6.089,00" &&
            linhaGoogle.Cells["Cotação"].Value.ToString() == "SWISS";
        var tarifasDeVendedores = ConsultaGoogle.LerBagagem(paginaComAviso +
            "Reserve com a LufthansaCompanhia aérea\nR$ 6.089\nContinuar\n", new[] {
                new OfertaBagagemGoogle { Fornecedor = "Gotogate", Nome = "Outra tarifa", Preco = "6.089",
                    Texto = "1 bagagem de mão incluída\n1 bagagem despachada incluída" },
                new OfertaBagagemGoogle { Fornecedor = "Lufthansa", Nome = "Economy Light", Preco = "6.089",
                    Texto = "1 bagagem de mão incluída\nSem bagagem despachada" }
            });
        precoDireto &= tarifasDeVendedores.NomeOferta == "Economy Light" &&
            tarifasDeVendedores.Volta.Despachada == false && !ofertaExcluida.ReservaDireta &&
            ofertaExcluida.Total == 6059m;
        var outraAgenciaExcluida = ConsultaGoogle.LerBagagem(paginaComAviso +
            "Reserve com a Flightnetwork\nR$ 6.059\nContinuar\n");
        string paginaComCartoes = inicioResumo + "R$ 6.368\nMenor preço total\n" + voosSelecionados +
            "Opções de reserva\nReserve com a ITACompanhia aérea\nOcultar opções\n" +
            "Economy Light\nR$\u00a06.465\n1 bagagem de mão incluída\nSem bagagem despachada\nContinuar\n" +
            "Economy Comfort\nR$ 7.130\n1 bagagem de mão incluída\n1 bagagem despachada incluída\nContinuar\n" +
            "Reserve com a Flightnetwork\nR$ 6.368\nContinuar\n";
        var cartaoItaliana = ConsultaGoogle.LerBagagem(paginaComCartoes.Replace("\n", "\r\n"));
        var cartaoItalianaSemAgencia = ConsultaGoogle.LerBagagem(paginaComCartoes
            .Replace("R$ 6.368\nMenor", "R$ 6.465\nMenor").Split(new[] { "Reserve com a Flightnetwork" },
                StringSplitOptions.None)[0]);
        var resumoDaSwiss = ConsultaGoogle.LerBagagem(inicioResumo + "R$ 6.440\nMenor preço total\n" +
            voosSelecionados + "1 bagagem de mão incluída\nUma bagagem despachada cobrada à parte\n" +
            "Não há informações sobre a tarifa de bagagem para reservas com SWISS\n" +
            "Opções de reserva\nReserve com a SWISSCompanhia aérea\nR$ 6.440\nContinuar\n");
        bool osDoisFormatosDeBagagem = new[] { cartaoItaliana, cartaoItalianaSemAgencia }.All(cartao =>
            cartao.ReservaDireta && cartao.Fornecedor == "ITA" && cartao.Total == 6465m &&
            cartao.NomeOferta == "Economy Light" && cartao.FranquiaCompleta &&
            cartao.Ida.Mao == true && cartao.Volta.Mao == true &&
            cartao.Ida.Despachada == false && cartao.Volta.Despachada == false) &&
            resumoDaSwiss.ReservaDireta && resumoDaSwiss.Fornecedor == "SWISS" && resumoDaSwiss.Total == 6440m &&
            resumoDaSwiss.MostrarResumoDosVoos && resumoDaSwiss.IdaDosVoos.Mao == true &&
            resumoDaSwiss.VoltaDosVoos.Despachada == false && !resumoDaSwiss.FranquiaCompleta;
        bool bagagemDaTarifa = ofertaBarataOculta.Estado == "sem-bagagem" && ofertaBarataOculta.MostrarResumoDosVoos &&
            ofertaExcluida.Estado == "sem-bagagem" && ofertaExcluida.Fornecedor == "Gotogate" &&
            !ofertaExcluida.FranquiaCompleta && !ofertaExcluida.Ida.TemDados &&
            TextoBagagem(ofertaExcluida) == "ⓘ Resumo dos voos\n✓ Bagagem de mão\n× Bagagem despachada" &&
            DetalharBagagem(ofertaExcluida).Contains("Flightnetwork ou Gotogate") &&
            outraAgenciaExcluida.Estado == "sem-bagagem" && outraAgenciaExcluida.MostrarResumoDosVoos &&
            ofertaComFranquia.FranquiaCompleta && precoDireto &&
            tarifaCerta.NomeOferta == economica.Nome && tarifaCerta.Total == 8317m &&
            tarifaCerta.Ida.Mao == true && tarifaCerta.Volta.Despachada == true &&
            tarifaSemDespacho.NomeOferta == semDespacho.Nome && tarifaSemDespacho.Volta.Despachada == false &&
            semOfertaDessePreco.Estado == "sem-bagagem" && !duasOfertasIncompletas.FranquiaCompleta;

        limiteResultados.Value = 5;
        var bagagensPedidas = new List<Pesquisa>();
        await ExecutarGoogle(paresDoGoogle, CancellationToken.None, (pesquisa, token, ida) =>
            Task.FromResult(new RespostaGoogle {
                Voo = vooSimulado, Total = 1000 + paresDoGoogle.IndexOf(pesquisa), Estado = "pronto"
            }),
            (viagem, token) =>
            {
                bagagensPedidas.Add(viagem.Pesquisa);
                return Task.FromResult(viagem.Pesquisa == paresDoGoogle[0]
                    ? ConsultaGoogle.LerBagagem(inicioResumo + "R$ 1.200\nMenor preço total\n" + voosSelecionados +
                        "1 bagagem de mão incluída\nUma bagagem despachada cobrada à parte")
                    : resumoPrecoOculto);
            });
        bool reordenouPeloResumo = bagagensPedidas.SequenceEqual(paresDoGoogle.Take(6)) &&
            cotacoesGoogle.Single(v => v.Pesquisa == paresDoGoogle[0]).TotalGoogle == 1200m &&
            cotacoesGoogle.Single(v => v.Pesquisa == paresDoGoogle[1]).TotalGoogle == 1001m &&
            cotacoesGoogle.Single(v => v.Pesquisa == paresDoGoogle[5]).BagagemGoogle == resumoPrecoOculto;
        limiteResultados.Value = 10;

        var rotaOriginal = new[] { origem.Text, destino.Text };
        InverterRota();
        bool inverteu = origem.Text == rotaOriginal[1] && destino.Text == rotaOriginal[0];
        InverterRota();
        inverteu = inverteu && origem.Text == rotaOriginal[0] && destino.Text == rotaOriginal[1];

        var inicioOriginal = deData.Value;
        var fimOriginal = ateData.Value;
        deData.Value = inicioOriginal.AddDays(7);
        bool calendarioAcompanhouIda = ateData.MinDate == deData.Value.Date && ateData.Value.Date == deData.Value.Date;
        ateData.Value = deData.Value.AddDays(2);
        deData.Value = inicioOriginal.AddDays(1);
        calendarioAcompanhouIda &= ateData.MinDate == deData.Value.Date && ateData.Value.Date == deData.Value.Date;
        try
        {
            ateData.Value = deData.Value.AddDays(-1);
            calendarioAcompanhouIda = false;
        }
        catch (ArgumentOutOfRangeException) { }
        deData.Value = inicioOriginal;
        ateData.Value = fimOriginal;

        bool configurouLimite = limiteResultados.Value == 10;
        var paresParaLimite = ParesSimulados(10, 31, 6, 2).Take(32).ToList();
        foreach (int maximo in new[] { 5, 30 })
        {
            limiteResultados.Value = maximo;
            int retornos = 0;
            await ExecutarGoogle(paresParaLimite, CancellationToken.None, (pesquisa, token, ida) =>
            {
                if (ida != null) retornos++;
                return Task.FromResult(new RespostaGoogle {
                    Voo = vooSimulado, Total = 2000 + paresParaLimite.IndexOf(pesquisa), Estado = "pronto"
                });
            });
            configurouLimite &= retornos == maximo && tabela.Rows.Cast<DataGridViewRow>()
                .Count(row => ((ViagemCotada)row.Tag).TotalGoogle.HasValue) == maximo;
        }
        limiteResultados.Value = 10;

        var amostraParalela = paresDoGoogle.Take(8).ToList();
        int ativas = 0, pico = 0, ativasDepois = 0, picoDepois = 0;
        var paresConsultados = new HashSet<Pesquisa>();
        await ExecutarGoogle(amostraParalela, CancellationToken.None, async (pesquisa, token, ida) =>
        {
            if (ida != null) return new RespostaGoogle { Voo = vooSimulado, Total = 1100, Estado = "pronto" };
            int indice = amostraParalela.IndexOf(pesquisa);
            bool depois = indice >= 4;
            paresConsultados.Add(pesquisa);
            pico = Math.Max(pico, ++ativas);
            if (depois) picoDepois = Math.Max(picoDepois, ++ativasDepois);
            try
            {
                await Task.Delay(indice == 1 ? 25 : 75, token);
                return indice == 1 ? new RespostaGoogle { Http = 503, Estado = "http" } :
                    new RespostaGoogle { Voo = vooSimulado, Total = 1100, Estado = "pronto" };
            }
            finally
            {
                ativas--;
                if (depois) ativasDepois--;
            }
        });
        bool buscaAteTres = pico == 3 && picoDepois == 1 && paresConsultados.Count == amostraParalela.Count;

        var paresDaAmostra = paresDoGoogle.Take(2).ToList();
        int buscasDeIda = 0, buscasDeVolta = 0;
        limiteResultados.Value = 10;
        await ExecutarGoogle(paresDaAmostra, CancellationToken.None, (pesquisa, token, ida) =>
        {
            int preco = pesquisa == paresDaAmostra[0] ? 1000 : 1500;
            if (ida == null) buscasDeIda++; else buscasDeVolta++;
            var opcoes = Enumerable.Range(0, 5).Select(i => new OpcaoGoogle {
                Total = preco, Voo = new VooGoogle {
                    Companhias = "Companhia aérea",
                    Partida = (i + 10) + ":00",
                    Segmentos = new[] { new SegmentoGoogle {
                        Origem = ida == null ? "GRU" : "CPT", Destino = ida == null ? "CPT" : "GRU",
                        Data = ida == null ? pesquisa.DataIda : pesquisa.DataVolta,
                        Companhia = "G3", Numero = (i + 100).ToString()
                    } }
                }
            }).ToArray();
            return Task.FromResult(new RespostaGoogle {
                Estado = "pronto", Http = 200, Total = opcoes[0].Total, Voo = opcoes[0].Voo, Opcoes = opcoes
            });
        });
        var empatadas = ViagensExibidas().Where(v => v.TotalGoogle.HasValue).ToList();
        bool guardouEmpates = buscasDeIda == 2 && buscasDeVolta <= 10 && empatadas.Count == 10 &&
            empatadas.All(v => v.VoltaGoogle != null) &&
            empatadas.GroupBy(v => v.Pesquisa).All(g => g.Count() == 5 &&
                g.Select(v => v.IdaGoogle.Identidade + ":" + v.VoltaGoogle.Identidade).Distinct().Count() == 5);

        var tentativasPorPar = new Dictionary<Pesquisa, int>();
        bool recuperouVolta = false;
        int tentativasDaVolta = 0;
        var paresIntermitentes = paresDoGoogle.Take(5).ToList();
        int totalRecuperado = await ExecutarGoogle(paresIntermitentes, CancellationToken.None, (pesquisa, token, ida) =>
        {
            int tentativa;
            if (ida != null)
            {
                if (pesquisa == paresIntermitentes[1] && ++tentativasDaVolta == 1)
                    return Task.FromResult(new RespostaGoogle { Estado = "google-indisponivel", CodigoGoogle = 13, Http = 200 });
                if (pesquisa == paresIntermitentes[1]) recuperouVolta = true;
            }
            else
            {
                tentativasPorPar.TryGetValue(pesquisa, out tentativa);
                tentativasPorPar[pesquisa] = ++tentativa;
                if ((pesquisa == paresIntermitentes[1] || pesquisa == paresIntermitentes[3]) && tentativa == 1)
                    return Task.FromResult(new RespostaGoogle { Estado = "google-indisponivel", CodigoGoogle = 13, Http = 200 });
            }
            return Task.FromResult(new RespostaGoogle { Estado = "pronto", Voo = vooSimulado, Total = 1200 });
        });
        bool repetiuCadaPar = totalRecuperado == 5 && recuperouVolta && tentativasDaVolta == 2 &&
            tentativasPorPar.Values.Count(n => n == 2) == 2 && cotacoesGoogle.All(v => v.VoltaGoogle != null);

        var curta = new ViagemCotada {
            Pesquisa = new Pesquisa { Ida = par.Ida, Volta = par.Ida.AddDays(3) }, TotalGoogle = 1200,
            IdaGoogle = new VooGoogle { Minutos = 95 }, VoltaGoogle = new VooGoogle { Minutos = 190 }
        };
        var longa = new ViagemCotada {
            Pesquisa = new Pesquisa { Ida = par.Ida.AddDays(2), Volta = par.Ida.AddDays(9) }, TotalGoogle = 1300,
            IdaGoogle = new VooGoogle { Minutos = 180 }, VoltaGoogle = new VooGoogle { Minutos = 100 }
        };
        var pendencia = new ViagemCotada {
            Pesquisa = new Pesquisa { Ida = par.Ida, Volta = par.Ida.AddDays(5) }, TotalGoogle = 1100,
            IdaGoogle = new VooGoogle { Minutos = 130 }
        };
        MostrarMelhores(new[] { curta, longa, pendencia }, false);
        Func<ViagemCotada[]> googleExibidas = () => ViagensExibidas().Where(v => v.TotalGoogle.HasValue).ToArray();
        AlternarOrdenacao("Ida");
        bool ordenouTrechos = googleExibidas().SequenceEqual(new[] { curta, pendencia, longa });
        AlternarOrdenacao("Ida");
        ordenouTrechos &= googleExibidas().SequenceEqual(new[] { longa, pendencia, curta });
        AlternarOrdenacao("Volta");
        ordenouTrechos &= googleExibidas().SequenceEqual(new[] { longa, curta, pendencia });
        AlternarOrdenacao("Volta");
        ordenouTrechos &= googleExibidas().SequenceEqual(new[] { curta, longa, pendencia });
        AlternarOrdenacao("Dias");
        ordenouTrechos &= googleExibidas().SequenceEqual(new[] { curta, pendencia, longa });
        AlternarOrdenacao("Dias");
        ordenouTrechos &= googleExibidas().SequenceEqual(new[] { longa, pendencia, curta }) &&
            tabela.Columns["Dias"].HeaderCell.SortGlyphDirection == SortOrder.Descending;

        bool passou = emParalelo && sessoesSeparadas && independencia && janelaCabe && googleNaTabela && buscaAteTres && ordenouTrechos &&
            guardouEmpates && repetiuCadaPar && calendarioAcompanhouIda && osDoisFormatosDeBagagem &&
            googleSemCotacao && googleIdentificouErro && novaTentativaGoogle && autoVoltaGoogle &&
            completouLoteAposFalhas && voltasAposBloqueio == 0 && bagagemCorreta && bagagemDaTarifa && reordenouPeloResumo && inverteu && configurouLimite &&
            janeiro.Count == 119 && cruzaMes && datasInclusivas && precoConjunto && semResumoFicaPendente &&
            resultado.Item1 == 3 && reduzConsultas && combinouLocalmente &&
            cobriuOutubroSemRepetir && preservouPrimeiroPreco &&
            diagnostico.Count(linha => linha.Contains(";1;erro-site;200")) == 3 &&
            diagnostico.Count(linha => linha.Contains(";2;pronto;200")) == 3 &&
            diagnostico.All(linha => !string.IsNullOrEmpty(linha.Split(';')[5])) &&
            par.Endereco(false).Contains("sort=PRICE%2Casc");
        TerminarTeste(passou, "Pares em janeiro: " + janeiro.Count + " | Cruzamento de meses: " + cruzaMes +
            " | Exemplo 1 a 15, 10 dias: " + datasInclusivas +
            " | Campos e tabela cabem na janela: " + janelaCabe +
            " (" + larguraColunas + "/" + tabela.ClientSize.Width + " px; " +
            string.Join(", ", foraDaJanela.Select(c => (c.AccessibleName ?? c.GetType().Name) + " " +
                c.RectangleToScreen(c.ClientRectangle))) + ")" +
            "\nGRU–CPT 1.814,65 + 1.995,07 = 3.809,72: " + precoConjunto +
            " | Sem resumo fica pendente: " + semResumoFicaPendente +
            "\nTotal do Google e botão de conferência: " + googleNaTabela +
            " | " + resumoDaLinhaGoogle +
            "\nAtalho sem cotação: " + googleSemCotacao + " | Erro interno identificado: " + googleIdentificouErro +
            " | Retentativa ao final do lote: " + novaTentativaGoogle +
            "\nVoltas automáticas dos dez melhores, com conferência de preço: " + autoVoltaGoogle +
            "\n161 pares consultados apesar de erros persistentes: " + completouLoteAposFalhas +
            " | Voltas consultadas após bloqueio de acesso: " + voltasAposBloqueio +
            "\nPadrão 10 e limites de 5 e 30 opções: " + configurouLimite +
            " | Rota invertida: " + inverteu + " | Bagagem por trecho e com preço oculto: " + bagagemCorreta +
            " | Bagagem da oferta de mesmo preço: " + bagagemDaTarifa +
            " | Ordem pelo preço do resumo: " + reordenouPeloResumo +
            "\nCartão da tarifa ITA e resumo dos voos SWISS: " + osDoisFormatosDeBagagem +
            "\nPreço direto com bagagem da mesma companhia: " + precoDireto +
            " | Calendário Até acompanha De e bloqueia datas anteriores: " + calendarioAcompanhouIda +
            "\nTrês consultas e recuo para uma após erro: " + buscaAteTres +
            " | Ordenação por minutos da ida e da volta e por dias: " + ordenouTrechos +
            "\nCinco combinações distintas por par com empate: " + guardouEmpates +
            " | Retentativa por par e por volta: " + repetiuCadaPar +
            "\nTriagem em junho: " + amostrasJunho + " cotações simuladas para " + junho.Count +
            " pares | Reaproveitou as datas: " + reduzConsultas + " | Combinou localmente: " + combinouLocalmente +
            "\nOutubro: " + consultasOutubro.Count + " consultas para " + outubro.Count +
            " pares | Sem datas repetidas: " + cobriuOutubroSemRepetir +
            " | Preservou o preço de 1–6 ao buscar a volta do dia 4: " + preservouPrimeiroPreco +
            "\nReais: " + resultado.Item1 + " " + resultado.Item2 +
            "\nMilhas: " + rMilhas.Item1 + " " + rMilhas.Item2 +
            "\nLinhas: " + string.Join(", ", tabela.Rows.Cast<DataGridViewRow>()
                .Select(row => row.Cells[6].Value + " / " + row.Cells[7].Value)) +
            "\nTrês falhas na primeira rodada e três sucessos na segunda: " +
            diagnostico.Count(linha => linha.Contains(";2;pronto;200")) +
            "\nBuscas em paralelo: " + emParalelo + " | Sessões separadas: " + sessoesSeparadas +
            " | Reais continuam ao pedir login em milhas: " + independencia);
    }

    private static List<Pesquisa> ParesSimulados(int mes, int ultimoDia, int duracao, int flexibilidade)
    {
        var inicio = new DateTime(2027, mes, 1);
        return PlanejarViagens.Datas(inicio, new DateTime(2027, mes, ultimoDia), duracao, flexibilidade, inicio)
            .Select(p => new Pesquisa { Origem = "GRU", Destino = "CPT", Ida = p.Ida, Volta = p.Volta, Adultos = 1 })
            .OrderBy(p => Math.Abs(p.Dias - duracao)).ToList();
    }

    private static ViagemCotada PrecoSimulado(Pesquisa par)
    {
        return new ViagemCotada {
            Ida = new TarifaTrecho { Reais = 1800 + par.Ida.Day, Chegada = "10:55", DiasAteChegada = 1 },
            Volta = new TarifaTrecho { Reais = 1900 + par.Volta.Value.Day, Partida = "09:55" }
        };
    }

    private void TerminarTeste(bool ok, string mensagem)
    {
        Saida = ok ? 0 : 1;
        File.WriteAllText(Path.Combine(pasta, "verificacao.txt"), (ok ? "OK\n" : "FALHA\n") + mensagem, Encoding.UTF8);
        Close();
    }

    private static Button Botao(string texto, bool destaque)
    {
        return new BotaoPassagens(texto, destaque);
    }
}

internal sealed class AndamentoBusca : TableLayoutPanel
{
    internal readonly Label Mensagem = new Label { AutoSize = true, ForeColor = EstiloPassagens.Secundario };
    internal readonly ProgressBar Barra = new ProgressBar { Dock = DockStyle.Top, Height = 6 };

    internal AndamentoBusca()
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        ColumnCount = 1;
        RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Margin = new Padding(0, 2, 0, 4);
        Mensagem.Margin = new Padding(0, 0, 0, 2);
        Controls.Add(Mensagem, 0, 0);
        Controls.Add(Barra, 0, 1);
        Resize += (s, e) => Mensagem.MaximumSize = new Size(Math.Max(350, ClientSize.Width - 5), 0);
        Visible = false;
    }
}

internal sealed class JanelaLatam : Form
{
    private readonly AbaLatam site;

    internal JanelaLatam(AbaLatam site)
    {
        this.site = site;
        Text = site.Milhas ? "LATAM · Entrar para pesquisar milhas" : "LATAM · Pesquisa em reais";
        Size = new Size(1060, 690);
        ShowInTaskbar = false;
        Opacity = 0;
        Controls.Add(site.Pagina.Controls[0]);
        var voltar = new Button { Dock = DockStyle.Top, Height = 34, Text = "Voltar à pesquisa" };
        voltar.Click += (s, e) => Ocultar();
        Controls.Add(voltar);
        FormClosing += (s, e) => {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Ocultar(); }
        };
    }

    protected override bool ShowWithoutActivation { get { return Opacity == 0; } }

    internal void Preparar(Form pai) { Show(pai); }

    internal void Mostrar(Form pai, bool entrar)
    {
        Opacity = 1;
        Activate();
        if (entrar && !AbaLatam.EhLogin(site.Navegador.Source))
            site.Navegador.CoreWebView2.Navigate(ConsultaFlexivel.InicioLatam);
    }

    internal void Ocultar()
    {
        Opacity = 0;
        if (Owner != null) Owner.Activate();
    }
}
