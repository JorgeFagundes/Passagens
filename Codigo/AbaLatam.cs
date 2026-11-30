using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class AbaLatam
{
    internal bool Milhas { get; private set; }
    internal string Nome { get { return Milhas ? "Com milhas" : "Em reais"; } }
    internal TabPage Pagina { get; private set; }
    internal WebView2 Navegador { get; private set; }
    internal bool Carregando { get; private set; }
    internal int Http { get; private set; }
    internal CoreWebView2WebErrorStatus ErroWeb { get; private set; }
    private ulong ultimaNavegacao;
    private readonly Label endereco = new Label { AutoSize = true };

    internal AbaLatam(bool milhas)
    {
        Milhas = milhas;
        Pagina = new TabPage(milhas ? "LATAM com milhas" : "LATAM em reais");
        Navegador = new WebView2 { Dock = DockStyle.Fill };
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        endereco.Text = "A página da LATAM abre aqui.";
        endereco.Padding = new Padding(9, 4, 9, 4);
        layout.Controls.Add(endereco, 0, 0);
        layout.Controls.Add(Navegador, 0, 1);
        Pagina.Controls.Add(layout);
    }

    internal async Task Iniciar(CoreWebView2Environment ambiente, bool simular, bool flexivel = false, bool privado = false)
    {
        if (privado)
        {
            var opcoes = ambiente.CreateCoreWebView2ControllerOptions();
            opcoes.IsInPrivateModeEnabled = true;
            await Navegador.EnsureCoreWebView2Async(ambiente, opcoes);
        }
        else await Navegador.EnsureCoreWebView2Async(ambiente);
        var web = Navegador.CoreWebView2;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsWebMessageEnabled = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.NavigationStarting += (s, e) => {
            Uri uri;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) || !EhSitioLatam(uri))
            {
                e.Cancel = true;
                endereco.Text = "Este endereço deve ser aberto no navegador padrão.";
                return;
            }
            ultimaNavegacao = e.NavigationId;
            Carregando = true;
            endereco.Text = uri.Host;
        };
        web.NavigationCompleted += (s, e) => {
            if (e.NavigationId != ultimaNavegacao) return;
            Http = e.HttpStatusCode;
            ErroWeb = e.WebErrorStatus;
            Carregando = false;
        };
        web.NewWindowRequested += (s, e) => {
            e.Handled = true;
            Uri uri;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) && EhSitioLatam(uri))
                web.Navigate(uri.AbsoluteUri);
        };
        if (simular)
        {
            int primeirasConsultas = 0;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (s, e) => {
                Uri uri;
                if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out uri) && EhListaDeOfertas(uri))
                {
                    var parametros = HttpUtility.ParseQueryString(uri.Query);
                    if (flexivel && Milhas && parametros["destination"] == "SDU")
                    {
                        e.Response = ambiente.CreateWebResourceResponse(new MemoryStream(), 302, "Found",
                            "Location: https://auth.latamairlines.com/u/login/identifier");
                        return;
                    }
                    bool retorno = parametros["retorno_teste"] == "1";
                    string rota = retorno ? "17:20 GIG<br>21:25 CGB" : "16:20 CGB<br>21:25 GIG";
                    string tarifa = parametros["redemption"] == "true"
                        ? (retorno ? "10.500 milhas<br>+ BRL 37,02" : "11.184 milhas<br>+ BRL 48,75")
                        : "427,65 Reais brasileiros<br>BRL 427,65";
                    string pagina = "<!doctype html><html><meta charset='utf-8'><body><h1>Escolha um voo de " +
                        (retorno ? "volta" : "ida") + "</h1><article>" + rota +
                        "<p>Por pessoa a partir de<br>" + tarifa + "</p></article></body></html>";
                    if (flexivel)
                    {
                        string origem = HttpUtility.HtmlEncode(parametros["origin"]);
                        string destino = HttpUtility.HtmlEncode(parametros["destination"]);
                        string ida = retorno ? destino : origem;
                        string volta = retorno ? origem : destino;
                        var redimir = parametros["redemption"] == "true";
                        int dia = int.Parse(parametros["outbound"].Substring(8,2));
                        bool cabo = origem == "GRU" && destino == "CPT";
                        string horaIda = cabo ? "22:45" : "16:20";
                        string horaChegadaIda = cabo ? "10:55<sup>+1</sup>" : "21:25";
                        string resumo = "";
                        if (retorno && parametros["inbound"].Substring(8,2) != "29")
                        {
                            string precoIda = redimir ? (10000 + dia) + " milhas<br>+ BRL 48,75" :
                                cabo ? "BRL 1.814,65" : "BRL " + (400 + dia) + ",65";
                            resumo = "<h1>Resumo de sua viagem</h1><article>" +
                                "Voo direto. Preço por passageiro a partir de 1814.65 Reais brasileiros.<br>" +
                                horaIda + " " + origem + "<br>" +
                                horaChegadaIda + " " + destino + "<br>Preço por passageiro<br>" +
                                precoIda + "<br>Alterar sua seleção</article>";
                        }
                        tarifa = redimir ? (10000 + dia) + " milhas<br>+ BRL 48,75"
                            : cabo ? (retorno ? "BRL 1.995,07" : "BRL 1.814,65") :
                                "BRL " + (400 + dia + (retorno ? 5 : 0)) + ",65";
                        pagina = "<!doctype html><meta charset='utf-8'>" + resumo + "<h1>Escolha um voo de " +
                            (retorno ? "volta" : "ida") + "</h1>" +
                            "<div data-testid='wrapper-card-flight-0'>" +
                            "<div role='button' data-testid='wrapper-card-header-0' " +
                            "onclick=\"document.getElementById('escolher').hidden=false\">" +
                            (retorno ? "09:55" : horaIda) + " " + ida + "<br>" +
                            (retorno ? "20:35" : horaChegadaIda) + " " + volta + "<br>Por pessoa a partir de<br>" +
                            tarifa + "<br>Inclui taxas e impostos</div></div>" +
                            "<div role='button' hidden id='escolher' data-testid='bundle-detail-0-flight-select' " +
                            "onclick=\"this.innerText='Adicionado';document.getElementById('continuar').hidden=false\">" +
                            "Escolher a tarifa LIGHT e passa para o voo seguinte</div>" +
                            "<button type='button' id='continuar' hidden data-testid='latam-plus-continue' " +
                            "aria-label='Continuar e passar para o voo seguinte' onclick=\"location.href+='&amp;retorno_teste=1'\">Continuar</button>";
                        if (!Milhas && !retorno && parametros["trip"] == "RT" && ++primeirasConsultas <= 3)
                            pagina = "<!doctype html><meta charset='utf-8'><p>Tivemos um problema com os resultados. Tente novamente.</p>";
                    }
                    e.Response = ambiente.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(pagina)),
                        200, "OK", "Content-Type: text/html; charset=utf-8");
                }
                else if (flexivel && EhLogin(uri))
                {
                    e.Response = ambiente.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes("<p>Fazer login</p>")),
                        200, "OK", "Content-Type: text/html; charset=utf-8");
                }
                else
                {
                    e.Response = ambiente.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "");
                }
            };
        }
    }

    internal void Navegar(Pesquisa pesquisa)
    {
        Navegar(pesquisa, Milhas);
    }

    internal void Navegar(Pesquisa pesquisa, bool milhas)
    {
        Carregando = true;
        ultimaNavegacao = 0;
        Http = 0;
        ErroWeb = CoreWebView2WebErrorStatus.Unknown;
        Navegador.CoreWebView2.Navigate(pesquisa.Endereco(milhas));
    }

    private static bool EhSitioLatam(Uri uri)
    {
        if (uri == null || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        foreach (string dominio in new[] { "latamairlines.com", "latam.com", "latampass.com" })
        {
            if (uri.Host.Equals(dominio, StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith("." + dominio, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static bool EhListaDeOfertas(Uri uri)
    {
        return EhSitioLatam(uri) && uri.Host == "www.latamairlines.com" &&
            uri.AbsolutePath.TrimEnd('/') == "/br/pt/oferta-voos";
    }

    internal static bool EhLogin(Uri uri)
    {
        return EhSitioLatam(uri) &&
            (uri.Host == "auth.latamairlines.com" || uri.Host == "accounts.latamairlines.com") &&
            (uri.AbsolutePath.StartsWith("/u/login", StringComparison.Ordinal) ||
             uri.AbsolutePath == "/authorize");
    }
}
