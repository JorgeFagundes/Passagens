using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class NavegadorGoogle : Form
{
    private const string LerScripts = @"Array.from(document.scripts)
        .filter(s => s.classList.contains('ds:0') || s.classList.contains('ds:1'))
        .map(s => s.outerHTML).join('')";
    private const string ObservarListaCarregada = @"(() => {
        if (location.origin !== 'https://www.google.com' || location.pathname.replace(/\/$/, '') !== '/travel/flights') return;
        const listas = window.__passagensListas = [];
        const fetchOriginal = window.fetch;
        const caminho = '/_/FlightsFrontendUi/data/travel.frontend.flights.FlightsFrontendService/GetShoppingResults';
        window.fetch = function (pedido) {
            let dadosDoPedido;
            try {
                if (pedido instanceof Request && pedido.method === 'POST') {
                    const url = new URL(pedido.url);
                    if (url.origin === location.origin && url.pathname === caminho) dadosDoPedido = pedido.clone().text().catch(() => null);
                }
            } catch (_) {}
            const consulta = fetchOriginal.apply(this, arguments);
            if (dadosDoPedido) consulta.then(async resposta => {
                if (!resposta.ok || !resposta.body) return;
                const copia = resposta.clone();
                const corpo = new URLSearchParams(await dadosDoPedido).get('f.req');
                if (!corpo) return;
                const filtros = JSON.parse(JSON.parse(corpo)[1])[1];
                const recorte = [];
                for (const i of [5, 6, 13]) recorte[i] = filtros[i];
                const lista = { Filtros: JSON.stringify(recorte), Quadros: [], Encerrada: false };
                listas.push(lista);
                if (listas.length > 3) listas.shift();
                const leitor = copia.body.getReader();
                const utf8 = new TextDecoder();
                let pendente = '';
                let bytes = 0;
                try {
                    while (true) {
                        const parte = await leitor.read();
                        if (parte.done) break;
                        bytes += parte.value.byteLength;
                        if (bytes > 2097152) {
                            leitor.cancel().catch(() => {});
                            break;
                        }
                        pendente += utf8.decode(parte.value, {stream: true});
                        const linhas = pendente.split('\n');
                        pendente = linhas.pop();
                        for (const linha of linhas) if (linha.startsWith('[[""wrb.fr"",')) {
                            lista.Quadros.push(linha.trim());
                            if (lista.Quadros.length > 5) lista.Quadros.shift();
                        }
                    }
                    if (pendente.startsWith('[[""wrb.fr"",')) lista.Quadros.push(pendente.trim());
                } finally {
                    lista.Encerrada = true;
                }
            }).catch(() => {});
            return consulta;
        };
    })()";
    private const string LerResumo = @"(precoParaExpandir => {
        const texto = document.body ? document.body.innerText : '';
        const ofertas = [];
        const linhas = el => (el.innerText || '').split('\n').map(x => x.trim());
        const valor = /^R\$\s*(\d[\d.]*(?:,\d{2})?)$/;
        const titulos = 'h3,[role=heading][aria-level=""3""]';
        const vendedoresEm = conteudo => conteudo.filter(l => /^Reserve com /i.test(l));
        const nomeDeCompanhia = /\s*Companhia aérea$/i;
        const ehCompanhia = (vendedor, conteudo) => nomeDeCompanhia.test(vendedor) || conteudo.includes('Companhia aérea');
        if (!/^Opções de reserva$/im.test(texto)) return JSON.stringify({Texto: texto, Ofertas: ofertas});
        for (const titulo of document.querySelectorAll(titulos)) {
            if (!titulo.getClientRects().length) continue;
            const cabecalho = titulo.parentElement;
            const precos = linhas(cabecalho).map(l => l.match(valor)).filter(Boolean);
            if (precos.length !== 1) continue;
            for (let cartao = cabecalho; cartao && cartao !== document.body; cartao = cartao.parentElement) {
                if (cartao.querySelectorAll(titulos).length !== 1) break;
                const conteudo = linhas(cartao);
                if (conteudo.filter(l => l === 'Continuar').length !== 1) continue;
                let fornecedor = null;
                let direta = false;
                for (let bloco = cartao; bloco && bloco !== document.body; bloco = bloco.parentElement) {
                    const conteudoBloco = linhas(bloco);
                    const vendedores = vendedoresEm(conteudoBloco);
                    if (!vendedores.length) continue;
                    if (vendedores.length === 1) {
                        direta = ehCompanhia(vendedores[0], conteudoBloco);
                        fornecedor = vendedores[0].replace(/^Reserve com (?:a |o )?/i, '').replace(nomeDeCompanhia, '').trim();
                    }
                    break;
                }
                ofertas.push({Fornecedor: fornecedor, ReservaDireta: direta, Nome: titulo.innerText.trim(),
                    Preco: precos[0][1], Texto: conteudo.join('\n')});
                break;
            }
        }
        const maisReservas = /^Mais \d+ opções de reserva$/i;
        const mais = !window.__passagensExpandiuReservas &&
            Array.from(document.querySelectorAll('div, button, [role=button]')).find(el =>
                el.getClientRects().length && maisReservas.test((el.innerText || '').trim()) &&
                !Array.from(el.children).some(filho => maisReservas.test((filho.innerText || '').trim())));
        if (precoParaExpandir !== null) {
            const preco = l => Number(l.replace(/\./g, '').replace(',', '.'));
            if (mais) {
                window.__passagensExpandiuReservas = true;
                (mais.closest('button,[role=button],a,[jsaction]') || mais).click();
            }
            for (const botao of document.querySelectorAll('button[aria-expanded=false]')) {
                if (!botao.getClientRects().length || !/^(?:Veja as opções|Ver (?:as )?opções)$/i.test(botao.innerText.trim())) continue;
                for (let bloco = botao.parentElement; bloco && bloco !== document.body; bloco = bloco.parentElement) {
                    const conteudo = linhas(bloco);
                    const vendedores = vendedoresEm(conteudo);
                    if (!vendedores.length) continue;
                    if (vendedores.length > 1) break;
                    const precos = conteudo.map(l => l.match(valor)).filter(Boolean);
                    if (precos.some(p => preco(p[1]) === precoParaExpandir) ||
                        (!precos.length && ehCompanhia(vendedores[0], conteudo))) {
                        botao.click();
                        break;
                    }
                }
            }
        }
        return JSON.stringify({Texto: texto, Ofertas: ofertas, ReservasReveladas: !mais});
    })";
    private readonly WebView2 navegador = new WebView2 { Dock = DockStyle.Fill };
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8388608 };
    private readonly SemaphoreSlim fila = new SemaphoreSlim(1, 1);

    internal NavegadorGoogle()
    {
        ShowInTaskbar = false;
        Opacity = 0;
        Size = new Size(1080, 800);
        Controls.Add(navegador);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    internal Task<RespostaGoogle> Buscar(Form dono, string perfil, Pesquisa pesquisa, CancellationToken cancelar,
        VooGoogle ida)
    {
        return LerPagina(dono, perfil, ConsultaGoogle.Endereco(pesquisa, ida), cancelar,
            async (web, http, limite) => {
                string html = await LerTexto(web, LerScripts, limite);
                var resposta = ConsultaGoogle.Ler(html, pesquisa, http, ida);
                if (resposta.Estado != "sem-tarifa") return resposta;

                if (pesquisa.MaximoEscalas.HasValue)
                {
                    var texto = await LerTexto(web, "document.body ? document.body.innerText : ''", limite);
                    if (ConsultaGoogle.SemVoosVisiveis(texto))
                    {
                        resposta.Estado = "sem-voos";
                        return resposta;
                    }
                }

                RespostaGoogle recuperada = null;
                var fim = DateTime.UtcNow.AddSeconds(8);
                do
                {
                    string dados = await LerTexto(web,
                        "JSON.stringify(window.__passagensListas || [])", limite);
                    var listas = json.Deserialize<ListaCarregada[]>(dados);
                    foreach (var lista in listas ?? new ListaCarregada[0])
                    {
                        if (!ConsultaGoogle.ConfereResultadosCarregados(lista.Filtros, pesquisa, ida)) continue;
                        var cotacao = ConsultaGoogle.LerResultadosCarregados(lista.Quadros, pesquisa, ida, http);
                        if (cotacao == null) continue;
                        recuperada = cotacao;
                        if (lista.Encerrada) return recuperada;
                    }
                    await Task.Delay(300, limite);
                } while (DateTime.UtcNow < fim);
                return recuperada ?? resposta;
            },
            (estado, http) => new RespostaGoogle { Estado = estado, Http = http });
    }

    private sealed class ListaCarregada
    {
        public string Filtros { get; set; }
        public string[] Quadros { get; set; }
        public bool Encerrada { get; set; }
    }

    internal Task<ResumoBagagemGoogle> BuscarBagagem(Form dono, string perfil, ViagemCotada viagem,
        CancellationToken cancelar)
    {
        string endereco = ConsultaGoogle.Endereco(viagem.Pesquisa, viagem.IdaGoogle, viagem.VoltaGoogle);
        string filtros = HttpUtility.ParseQueryString(new Uri(endereco).Query)["tfs"];
        return LerPagina(dono, perfil, endereco, cancelar,
            async (web, http, limite) => {
                if (HttpUtility.ParseQueryString(navegador.Source.Query)["tfs"] != filtros)
                    return new ResumoBagagemGoogle { Estado = "filtros-divergentes", Http = http };

                ResumoBagagemGoogle resumo = null;
                var fim = DateTime.UtcNow.AddSeconds(9);
                do
                {
                    string expandir = resumo != null && resumo.Estado != "sem-resumo"
                        ? (resumo.Total ?? viagem.TotalReais).ToString(CultureInfo.InvariantCulture)
                        : "null";
                    string dados = await LerTexto(web, LerResumo + "(" + expandir + ")", limite);
                    var pagina = json.Deserialize<PaginaDeReserva>(dados);
                    if (pagina == null)
                        return new ResumoBagagemGoogle { Estado = "formato-resumo", Http = http };
                    resumo = ConsultaGoogle.LerBagagem(pagina.Texto, pagina.Ofertas, viagem.TotalReais);
                    if (resumo.FranquiaCompleta && resumo.TemFornecedores && pagina.ReservasReveladas) break;
                    await Task.Delay(300, limite);
                } while (DateTime.UtcNow < fim);
                resumo.Http = http;
                return resumo;
            },
            (estado, http) => new ResumoBagagemGoogle { Estado = estado, Http = http });
    }

    private sealed class PaginaDeReserva
    {
        public string Texto { get; set; }
        public OfertaBagagemGoogle[] Ofertas { get; set; }
        public bool ReservasReveladas { get; set; }
    }

    private async Task<string> LerTexto(CoreWebView2 web, string script, CancellationToken cancelar)
    {
        var leitura = web.ExecuteScriptAsync(script);
        if (await Task.WhenAny(leitura, Task.Delay(Timeout.Infinite, cancelar)) != leitura)
            cancelar.ThrowIfCancellationRequested();
        return json.Deserialize<string>(await leitura) ?? "";
    }

    private async Task<T> LerPagina<T>(Form dono, string perfil, string endereco, CancellationToken cancelar,
        Func<CoreWebView2, int, CancellationToken, Task<T>> ler, Func<string, int, T> falha)
    {
        await fila.WaitAsync(cancelar);
        try
        {
            if (navegador.CoreWebView2 == null) await Iniciar(dono, perfil);
            cancelar.ThrowIfCancellationRequested();
            var web = navegador.CoreWebView2;
            var conclusao = new TaskCompletionSource<Tuple<string, int>>(TaskCreationOptions.RunContinuationsAsynchronously);
            ulong navegacao = 0;
            EventHandler<CoreWebView2NavigationStartingEventArgs> iniciou = (s, e) =>
            {
                navegacao = e.NavigationId;
                Uri uri;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) && EhPaginaDeVoos(uri)) return;
                e.Cancel = true;
                string estado = uri != null && ConsultaGoogle.EhVerificacao(uri.AbsoluteUri) ? "acesso" : "formato";
                conclusao.TrySetResult(Tuple.Create(estado, 0));
            };
            EventHandler<CoreWebView2NavigationCompletedEventArgs> terminou = (s, e) =>
            {
                if (e.NavigationId != navegacao) return;
                int http = e.HttpStatusCode;
                string estado = e.IsSuccess ? "carregado" :
                    http == 401 || http == 403 || http == 429 ? "acesso" : "http";
                conclusao.TrySetResult(Tuple.Create(estado, http));
            };

            web.NavigationStarting += iniciou;
            web.NavigationCompleted += terminou;
            try
            {
                using (var limite = CancellationTokenSource.CreateLinkedTokenSource(cancelar))
                {
                    limite.CancelAfter(TimeSpan.FromSeconds(18));
                    var parar = Task.Delay(Timeout.Infinite, limite.Token);
                    web.Navigate(endereco);
                    if (await Task.WhenAny(conclusao.Task, parar) == parar)
                        limite.Token.ThrowIfCancellationRequested();
                    var resposta = await conclusao.Task;
                    if (resposta.Item1 != "carregado") return falha(resposta.Item1, resposta.Item2);
                    if (!EhPaginaDeVoos(navegador.Source)) return falha("formato", resposta.Item2);
                    return await ler(web, resposta.Item2, limite.Token);
                }
            }
            finally
            {
                web.NavigationStarting -= iniciou;
                web.NavigationCompleted -= terminou;
            }
        }
        catch (OperationCanceledException)
        {
            if (navegador.CoreWebView2 != null) navegador.CoreWebView2.Stop();
            cancelar.ThrowIfCancellationRequested();
            return falha("tempo-esgotado", 0);
        }
        catch (Exception)
        {
            return falha("navegador-indisponivel", 0);
        }
        finally { fila.Release(); }
    }

    private async Task Iniciar(Form dono, string perfil)
    {
        if (!Visible) Show(dono);
        var ambiente = await CoreWebView2Environment.CreateAsync(null, perfil,
            new CoreWebView2EnvironmentOptions { Language = "pt-BR" });
        var opcoes = ambiente.CreateCoreWebView2ControllerOptions();
        opcoes.IsInPrivateModeEnabled = true;
        await navegador.EnsureCoreWebView2Async(ambiente, opcoes);
        var web = navegador.CoreWebView2;
        await web.AddScriptToExecuteOnDocumentCreatedAsync(ObservarListaCarregada);
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsWebMessageEnabled = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.NewWindowRequested += (s, e) => e.Handled = true;
        web.NavigationStarting += (s, e) =>
        {
            Uri uri;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) || !EhPaginaDeVoos(uri)) e.Cancel = true;
        };
    }

    private static bool EhPaginaDeVoos(Uri uri)
    {
        return uri != null && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            uri.Host == "www.google.com" && uri.AbsolutePath.TrimEnd('/') == "/travel/flights";
    }
}
