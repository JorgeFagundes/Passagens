using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.Script.Serialization;

// A Azul recusa a disponibilidade pedida pelo navegador embutido (o Akamai responde 403).
// A consulta usa então o navegador padrão: o app abre uma página local, a extensão Passagens
// conduz essa aba pelas buscas da Azul e devolve o texto exibido para ser interpretado aqui.
internal sealed class ConsultaAzul : IDisposable
{
    private const string HostAzul = "www.voeazul.com.br";
    private const string PaginaAzul = "/br/pt/home/selecao-voo";
    private const string Caminho = "/passagens/azul";
    private static readonly CultureInfo Brasil = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly CultureInfo FormatoUrl = CultureInfo.InvariantCulture;
    private static readonly TimeSpan LimiteContato = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan LimiteTrecho = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EsperaPorPedido = TimeSpan.FromSeconds(15);
    private static readonly Regex PontosIntegrais = new Regex(
        @"^[ \t ]*(?<valor>[1-9][\d.,   ]*)\s*(?:pontos|pts)\b(?!\s*\+)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex Numero = new Regex(@"[1-9][\d.,   ]*", RegexOptions.CultureInvariant);
    private static readonly Regex Horario = new Regex(
        @"\b(?<hora>(?:[01]\d|2[0-3]):[0-5]\d)\s*(?:\+\s*(?<dias>\d)\s*)?(?<aeroporto>[A-Z]{3})\b",
        RegexOptions.CultureInvariant);

    private readonly TcpListener servidor = new TcpListener(IPAddress.Loopback, 0);
    private readonly object trava = new object();
    private readonly string token;
    private readonly string arquivoDiagnostico;
    private readonly int porta;
    private TaskCompletionSource<bool> novidade = NovoSinal();
    private readonly TaskCompletionSource<bool> contato = NovoSinal();
    private Pedido atual;
    private int ultimoId;
    private bool contatada;
    private bool concluida;
    private bool descartada;

    internal ConsultaAzul(string pastaDados)
    {
        var bytes = new byte[16];
        using (var aleatorio = RandomNumberGenerator.Create()) aleatorio.GetBytes(bytes);
        token = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        arquivoDiagnostico = Path.Combine(pastaDados, "azul_ultima_leitura.txt");
        servidor.Start();
        porta = ((IPEndPoint)servidor.LocalEndpoint).Port;
        Task.Run(() => Aceitar());
    }

    // Página local aberta no navegador padrão. A extensão reconhece este endereço e assume a aba.
    internal string EnderecoInicial
    {
        get { return "http://127.0.0.1:" + porta.ToString(FormatoUrl) + Caminho + "?t=" + token; }
    }

    // Concluída quando a extensão assume a consulta; cancelada se a consulta acabar antes.
    internal Task Contato
    {
        get { return contato.Task; }
    }

    internal static string Endereco(Pesquisa pesquisa)
    {
        var filtros = new List<string> {
            "c[0].ds=" + Uri.EscapeDataString(pesquisa.Origem),
            "c[0].std=" + pesquisa.Ida.ToString("MM/dd/yyyy", FormatoUrl),
            "c[0].as=" + Uri.EscapeDataString(pesquisa.Destino)
        };
        if (pesquisa.Volta.HasValue)
        {
            filtros.Add("c[1].ds=" + Uri.EscapeDataString(pesquisa.Destino));
            filtros.Add("c[1].std=" + pesquisa.Volta.Value.ToString("MM/dd/yyyy", FormatoUrl));
            filtros.Add("c[1].as=" + Uri.EscapeDataString(pesquisa.Origem));
        }
        filtros.Add("p[0].t=ADT");
        filtros.Add("p[0].c=" + pesquisa.Adultos.ToString(FormatoUrl));
        filtros.Add("p[0].cp=false");
        filtros.Add("f.dl=3");
        filtros.Add("f.dr=3");
        filtros.Add("cc=PTS");
        filtros.Add(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(FormatoUrl));
        return "https://" + HostAzul + PaginaAzul + "?" + string.Join("&", filtros);
    }

    internal async Task<RespostaAzul> Buscar(Pesquisa trecho, CancellationToken cancelar)
    {
        var pedido = new Pedido { Trecho = trecho, Endereco = Endereco(trecho), Criado = DateTime.UtcNow };
        lock (trava)
        {
            if (descartada || concluida) return new RespostaAzul("extensao-parou", 0);
            pedido.Id = ++ultimoId;
            atual = pedido;
            Avisar();
        }
        try
        {
            while (!pedido.Resposta.Task.IsCompleted)
            {
                await Task.WhenAny(pedido.Resposta.Task, Task.Delay(400, cancelar));
                cancelar.ThrowIfCancellationRequested();
                lock (trava)
                {
                    var agora = DateTime.UtcNow;
                    if (!pedido.Entregue && agora - pedido.Criado > LimiteContato)
                        Encerrar(pedido, new RespostaAzul(contatada ? "extensao-parou" : "extensao-ausente", 0));
                    else if (pedido.Entregue && agora > pedido.Prazo)
                        Encerrar(pedido, new RespostaAzul(pedido.Leituras > 0 ? "sem-tarifa-legivel" : "tempo-esgotado", 0));
                }
            }
            var resposta = await pedido.Resposta.Task;
            SalvarLeitura(pedido, resposta);
            return resposta;
        }
        finally
        {
            lock (trava)
            {
                if (atual == pedido) atual = null;
            }
        }
    }

    // Avisa a extensão que a busca acabou e libera a porta pouco depois.
    internal void Concluir()
    {
        lock (trava)
        {
            if (concluida) return;
            concluida = true;
            Avisar();
        }
        Task.Delay(EsperaPorPedido + TimeSpan.FromSeconds(5)).ContinueWith(_ => Dispose());
    }

    public void Dispose()
    {
        lock (trava)
        {
            if (descartada) return;
            descartada = true;
            concluida = true;
            if (atual != null) Encerrar(atual, new RespostaAzul("extensao-parou", 0));
            Avisar();
        }
        contato.TrySetCanceled();
        try { servidor.Stop(); }
        catch (SocketException) { }
    }

    private void Encerrar(Pedido pedido, RespostaAzul resposta)
    {
        pedido.Resposta.TrySetResult(resposta);
        if (atual == pedido) atual = null;
    }

    private void Avisar()
    {
        var anterior = novidade;
        novidade = NovoSinal();
        anterior.TrySetResult(true);
    }

    private static JavaScriptSerializer Json()
    {
        return new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
    }

    private static TaskCompletionSource<bool> NovoSinal()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task Aceitar()
    {
        while (true)
        {
            TcpClient cliente;
            try { cliente = await servidor.AcceptTcpClientAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { return; }
            catch (InvalidOperationException) { return; }
            var atendimento = Task.Run(() => Atender(cliente));
        }
    }

    private async Task Atender(TcpClient cliente)
    {
        using (cliente)
        {
            try
            {
                var fluxo = cliente.GetStream();
                var requisicao = await LerRequisicao(fluxo).ConfigureAwait(false);
                if (requisicao == null) return;
                var resposta = await Responder(requisicao).ConfigureAwait(false);
                await Escrever(fluxo, resposta).ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }
    }

    private async Task<RespostaHttp> Responder(RequisicaoHttp requisicao)
    {
        string hostEsperado = "127.0.0.1:" + porta.ToString(FormatoUrl);
        if (requisicao.Host != hostEsperado || requisicao.Consulta["t"] != token)
            return RespostaHttp.Texto(403, "Acesso negado.");
        if (requisicao.Metodo == "GET" && requisicao.Caminho == Caminho)
            return RespostaHttp.Pagina(PaginaInicial);
        if (requisicao.Metodo == "POST" && requisicao.Caminho == Caminho + "/proximo")
            return RespostaHttp.Json(Json().Serialize(await EntregarPedido().ConfigureAwait(false)));
        if (requisicao.Metodo == "POST" && requisicao.Caminho == Caminho + "/leitura")
        {
            LeituraAzul leitura;
            try { leitura = Json().Deserialize<LeituraAzul>(requisicao.Corpo); }
            catch (ArgumentException) { return RespostaHttp.Texto(400, "Leitura inválida."); }
            catch (InvalidOperationException) { return RespostaHttp.Texto(400, "Leitura inválida."); }
            if (leitura == null) return RespostaHttp.Texto(400, "Leitura inválida.");
            return RespostaHttp.Json(Json().Serialize(new { Continuar = Receber(leitura) }));
        }
        return RespostaHttp.Texto(404, "Endereço desconhecido.");
    }

    private async Task<object> EntregarPedido()
    {
        var prazo = DateTime.UtcNow + EsperaPorPedido;
        while (true)
        {
            Task sinal;
            lock (trava)
            {
                contatada = true;
                contato.TrySetResult(true);
                if (concluida) return new { Fim = true };
                if (atual != null && !atual.Entregue && !atual.Resposta.Task.IsCompleted)
                {
                    atual.Entregue = true;
                    atual.Prazo = DateTime.UtcNow + LimiteTrecho;
                    return new { Id = atual.Id, Url = atual.Endereco };
                }
                sinal = novidade.Task;
            }
            var resta = prazo - DateTime.UtcNow;
            if (resta <= TimeSpan.Zero) return new { Esperar = true };
            await Task.WhenAny(sinal, Task.Delay(resta)).ConfigureAwait(false);
        }
    }

    // Devolve verdadeiro quando a extensão deve ler a página de novo.
    private bool Receber(LeituraAzul leitura)
    {
        Pedido pedido;
        lock (trava)
        {
            pedido = atual;
            if (pedido == null || pedido.Id != leitura.Id || !pedido.Entregue || pedido.Resposta.Task.IsCompleted)
                return false;
            if (leitura.Erro == "fechada")
            {
                Encerrar(pedido, new RespostaAzul("aba-fechada", 0));
                return false;
            }
            if (leitura.Erro != null)
            {
                Encerrar(pedido, new RespostaAzul("tempo-esgotado", 0));
                return false;
            }
            if (leitura.Texto == null) return DateTime.UtcNow < pedido.Prazo;
            pedido.Leituras++;
            pedido.Ultima = leitura;
        }

        Uri uri;
        var resposta = !Uri.TryCreate(leitura.Url, UriKind.Absolute, out uri) || !ConferePesquisa(uri, pedido.Trecho)
            ? new RespostaAzul("filtros-divergentes", 0)
            : Interpretar(leitura.Texto, leitura.Cartoes, pedido.Trecho, 0);
        lock (trava)
        {
            if (resposta.Estado != "aguardando") Encerrar(pedido, resposta);
            else if (DateTime.UtcNow >= pedido.Prazo) Encerrar(pedido, new RespostaAzul("sem-tarifa-legivel", 0));
            return !pedido.Resposta.Task.IsCompleted;
        }
    }

    // Guarda a última página lida para conferir a interpretação quando a Azul mudar o layout.
    private void SalvarLeitura(Pedido pedido, RespostaAzul resposta)
    {
        var leitura = pedido.Ultima;
        if (leitura == null) return;
        var texto = new StringBuilder();
        texto.AppendLine("Trecho: " + pedido.Trecho.Origem + " → " + pedido.Trecho.Destino + " em " + pedido.Trecho.DataIda);
        texto.AppendLine("Estado: " + resposta.Estado + (resposta.Tarifa == null ? "" :
            " · " + resposta.Tarifa.Milhas + " pontos (cheio " + resposta.Tarifa.MilhasSemDesconto + ") · " +
            resposta.Tarifa.Partida + " → " + resposta.Tarifa.Chegada));
        texto.AppendLine("Endereço: " + leitura.Url);
        foreach (var cartao in leitura.Cartoes ?? new CartaoAzul[0])
        {
            texto.AppendLine("----- cartão" + (cartao.Riscados != null && cartao.Riscados.Length > 0 ?
                " (riscados: " + string.Join(" | ", cartao.Riscados) + ")" : ""));
            texto.AppendLine(cartao.Texto);
        }
        texto.AppendLine("===== página");
        texto.AppendLine(leitura.Texto);
        try { File.WriteAllText(arquivoDiagnostico, texto.ToString(), Encoding.UTF8); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool EhSelecaoDeVoo(Uri uri)
    {
        return uri != null && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            uri.Host == HostAzul && uri.AbsolutePath.TrimEnd('/') == PaginaAzul;
    }

    private static bool ConferePesquisa(Uri uri, Pesquisa trecho)
    {
        if (!EhSelecaoDeVoo(uri)) return false;
        var filtros = HttpUtility.ParseQueryString(uri.Query);
        return filtros["cc"] == "PTS" && filtros["c[0].ds"] == trecho.Origem &&
            filtros["c[0].as"] == trecho.Destino && filtros["c[0].std"] == trecho.Ida.ToString("MM/dd/yyyy", FormatoUrl) &&
            filtros["p[0].c"] == trecho.Adultos.ToString(FormatoUrl) && filtros["p[0].t"] == "ADT" &&
            filtros["c[1].std"] == null;
    }

    internal static RespostaAzul Interpretar(string texto, IEnumerable<CartaoAzul> cartoes, Pesquisa trecho, int http)
    {
        texto = texto ?? "";
        if (Regex.IsMatch(texto, @"access denied|acesso negado|verifique se você é humano", RegexOptions.IgnoreCase))
            return new RespostaAzul("acesso", http);
        if (Regex.IsMatch(texto, @"ops!\s*tivemos um problema|não foi possível concluir sua solicitação", RegexOptions.IgnoreCase))
            return new RespostaAzul("erro-site", http);

        // A seta entre as cidades é um ícone, então o texto pode trazer apenas os nomes.
        string rotuloDaRota = @"\(" + Regex.Escape(trecho.Origem) + @"\)[\s\S]{0,160}?\(" +
            Regex.Escape(trecho.Destino) + @"\)\s*[-–]\s*(?:[\p{L}.]+\s+)?";
        string data = Regex.Escape(trecho.Ida.ToString("dd/MM", Brasil));
        bool diaCorreto = Regex.IsMatch(texto, rotuloDaRota + data + @"(?!\d)", RegexOptions.IgnoreCase);
        if (!diaCorreto) return new RespostaAzul("aguardando", http);
        if (Regex.IsMatch(texto, @"nenhum voo encontrado|não encontramos voos|\b0 voos encontrados\b", RegexOptions.IgnoreCase))
            return new RespostaAzul("sem-voos", http);

        // O layout da Azul muda com o tamanho da janela; sem cartões reconhecidos, os voos saem do texto.
        var melhor = MenorTarifa(cartoes, trecho) ?? MenorTarifa(CartoesDoTexto(texto, trecho), trecho);
        return melhor == null ? new RespostaAzul("aguardando", http) :
            new RespostaAzul("pronto", http) { Tarifa = melhor };
    }

    private static TarifaTrecho MenorTarifa(IEnumerable<CartaoAzul> cartoes, Pesquisa trecho)
    {
        return (cartoes ?? Enumerable.Empty<CartaoAzul>()).Select(cartao => LerTarifa(cartao, trecho))
            .Where(tarifa => tarifa != null).OrderBy(tarifa => tarifa.Milhas).ThenBy(tarifa => tarifa.Partida).FirstOrDefault();
    }

    // Cada voo começa no horário de partida da origem e vai até o próximo. O texto não diz o que está
    // riscado: com "Desconto ao titular" na página, o maior valor do voo é tomado como preço cheio.
    private static IEnumerable<CartaoAzul> CartoesDoTexto(string texto, Pesquisa trecho)
    {
        var partidas = Regex.Matches(texto, @"\b(?:[01]\d|2[0-3]):[0-5]\d\s*(?:\+\s*\d\s*)?" +
            Regex.Escape(trecho.Origem) + @"\b", RegexOptions.CultureInvariant).Cast<Match>().ToList();
        bool desconto = Regex.IsMatch(texto, @"desconto ao titular", RegexOptions.IgnoreCase);
        for (int i = 0; i < partidas.Count; i++)
        {
            int inicio = partidas[i].Index;
            int fim = i + 1 < partidas.Count ? partidas[i + 1].Index : texto.Length;
            yield return new CartaoAzul {
                Texto = texto.Substring(inicio, Math.Min(fim - inicio, 1600)),
                Riscados = desconto ? null : new string[0]
            };
        }
    }

    private static TarifaTrecho LerTarifa(CartaoAzul cartao, Pesquisa trecho)
    {
        if (cartao == null || string.IsNullOrEmpty(cartao.Texto)) return null;
        // Preço riscado = valor cheio de "Desconto ao titular". A tabela usa o valor com desconto.
        var riscados = new HashSet<long>((cartao.Riscados ?? new string[0])
            .Select(riscado => Numero.Match(riscado ?? "")).Where(m => m.Success).Select(m => Pontos(m.Value)).Where(v => v > 0));
        var vigentes = PontosIntegrais.Matches(cartao.Texto).Cast<Match>()
            .Select(m => Pontos(m.Groups["valor"].Value)).Where(v => v > 0 && !riscados.Contains(v)).ToList();
        if (vigentes.Count == 0) return null;
        long pontos = vigentes.Min();
        // Riscados nulo: cartão lido só do texto, sem saber o que está riscado.
        long cheio = cartao.Riscados == null ? vigentes.Max() : riscados.Where(v => v > pontos).DefaultIfEmpty(pontos).Max();

        var horarios = Horario.Matches(cartao.Texto).Cast<Match>();
        var partida = horarios.FirstOrDefault(hora => hora.Groups["aeroporto"].Value == trecho.Origem);
        var chegada = partida == null ? null : horarios.FirstOrDefault(hora => hora.Index > partida.Index &&
            hora.Groups["aeroporto"].Value == trecho.Destino);
        if (partida == null || chegada == null) return null;
        int diasAteChegada;
        int.TryParse(chegada.Groups["dias"].Value, out diasAteChegada);
        return new TarifaTrecho {
            Milhas = pontos, MilhasSemDesconto = cheio, Partida = partida.Groups["hora"].Value,
            Chegada = chegada.Groups["hora"].Value, DiasAteChegada = diasAteChegada
        };
    }

    private static long Pontos(string texto)
    {
        long valor;
        return long.TryParse(Regex.Replace(texto ?? "", @"[^\d]", ""), NumberStyles.None, FormatoUrl, out valor) ? valor : 0;
    }

    private static async Task<RequisicaoHttp> LerRequisicao(NetworkStream fluxo)
    {
        var cabecalho = new MemoryStream();
        var buffer = new byte[8192];
        int fimDoCabecalho = -1;
        while (fimDoCabecalho < 0)
        {
            int lidos = await fluxo.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            if (lidos == 0) return null;
            cabecalho.Write(buffer, 0, lidos);
            if (cabecalho.Length > 16384) return null;
            fimDoCabecalho = Localizar(cabecalho.GetBuffer(), (int)cabecalho.Length);
        }
        byte[] dados = cabecalho.ToArray();
        var linhas = Encoding.ASCII.GetString(dados, 0, fimDoCabecalho).Split(new[] { "\r\n" }, StringSplitOptions.None);
        var inicio = linhas[0].Split(' ');
        if (inicio.Length != 3) return null;
        var campos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var linha in linhas.Skip(1))
        {
            int separador = linha.IndexOf(':');
            if (separador > 0) campos[linha.Substring(0, separador).Trim()] = linha.Substring(separador + 1).Trim();
        }
        string tamanhoTexto;
        int tamanho = 0;
        if (campos.TryGetValue("Content-Length", out tamanhoTexto) &&
            (!int.TryParse(tamanhoTexto, NumberStyles.None, FormatoUrl, out tamanho) || tamanho > 4 * 1024 * 1024))
            return null;
        var corpo = new MemoryStream();
        corpo.Write(dados, fimDoCabecalho + 4, dados.Length - fimDoCabecalho - 4);
        while (corpo.Length < tamanho)
        {
            int lidos = await fluxo.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            if (lidos == 0) return null;
            corpo.Write(buffer, 0, lidos);
        }
        string alvo = inicio[1];
        int interrogacao = alvo.IndexOf('?');
        string host;
        campos.TryGetValue("Host", out host);
        return new RequisicaoHttp {
            Metodo = inicio[0],
            Caminho = interrogacao < 0 ? alvo : alvo.Substring(0, interrogacao),
            Consulta = HttpUtility.ParseQueryString(interrogacao < 0 ? "" : alvo.Substring(interrogacao + 1)),
            Host = host,
            Corpo = Encoding.UTF8.GetString(corpo.GetBuffer(), 0, Math.Min((int)corpo.Length, tamanho))
        };
    }

    private static int Localizar(byte[] dados, int tamanho)
    {
        for (int i = 3; i < tamanho; i++)
            if (dados[i - 3] == '\r' && dados[i - 2] == '\n' && dados[i - 1] == '\r' && dados[i] == '\n') return i - 3;
        return -1;
    }

    private static async Task Escrever(NetworkStream fluxo, RespostaHttp resposta)
    {
        byte[] corpo = Encoding.UTF8.GetBytes(resposta.Corpo);
        string cabecalho = "HTTP/1.1 " + resposta.Status.ToString(FormatoUrl) + " " + (resposta.Status == 200 ? "OK" : "Erro") + "\r\n" +
            "Content-Type: " + resposta.Tipo + "\r\n" +
            "Content-Length: " + corpo.Length.ToString(FormatoUrl) + "\r\n" +
            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n" +
            "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'\r\n" +
            "Connection: close\r\n\r\n";
        byte[] inicio = Encoding.ASCII.GetBytes(cabecalho);
        await fluxo.WriteAsync(inicio, 0, inicio.Length).ConfigureAwait(false);
        await fluxo.WriteAsync(corpo, 0, corpo.Length).ConfigureAwait(false);
    }

    private const string EstiloPagina = @"<style>
        body { font: 16px/1.5 'Segoe UI', system-ui, sans-serif; color: #1b2433; background: #f4f6fb; margin: 0; }
        main { max-width: 38rem; margin: 5rem auto; padding: 2rem; background: #fff; border-radius: 12px;
               box-shadow: 0 1px 3px rgba(20, 30, 60, .12); }
        h1 { font-size: 1.35rem; margin: 0 0 .75rem; }
        #ajuda { display: none; border-top: 1px solid #dde3ee; margin-top: 1.25rem; padding-top: 1rem; }
        code { background: #eef2f8; padding: 0 .3rem; border-radius: 4px; }
    </style>";

    private const string PaginaInicial = @"<!doctype html><html lang=""pt-BR""><head><meta charset=""utf-8"">
        <meta name=""viewport"" content=""width=device-width, initial-scale=1""><title>Passagens · Azul</title>" + EstiloPagina + @"</head>
        <body><main><h1>Preparando a consulta da Azul…</h1>
        <p>A extensão Passagens fecha esta aba e pesquisa os preços em pontos numa janela minimizada,
        que se fecha sozinha no fim. Os resultados aparecem no aplicativo.</p>
        <div id=""ajuda""><p><strong>A extensão Passagens não respondeu neste navegador.</strong></p>
        <p>Abra <code>chrome://extensions</code> (ou <code>edge://extensions</code>), ative o <em>Modo do desenvolvedor</em>,
        clique em <em>Carregar sem compactação</em> e selecione a pasta <code>Extensao</code> do Passagens.
        Se ela já estiver instalada, clique em <em>Recarregar</em>. Depois, pesquise de novo no aplicativo.</p></div>
        </main><script>setTimeout(function () { document.getElementById('ajuda').style.display = 'block'; }, 8000);</script>
        </body></html>";

    private sealed class Pedido
    {
        internal int Id;
        internal Pesquisa Trecho;
        internal string Endereco;
        internal DateTime Criado;
        internal bool Entregue;
        internal DateTime Prazo;
        internal int Leituras;
        internal LeituraAzul Ultima;
        internal readonly TaskCompletionSource<RespostaAzul> Resposta =
            new TaskCompletionSource<RespostaAzul>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class RequisicaoHttp
    {
        internal string Metodo;
        internal string Caminho;
        internal NameValueCollection Consulta;
        internal string Host;
        internal string Corpo;
    }

    private sealed class RespostaHttp
    {
        internal int Status;
        internal string Tipo;
        internal string Corpo;

        internal static RespostaHttp Texto(int status, string corpo)
        {
            return new RespostaHttp { Status = status, Tipo = "text/plain; charset=utf-8", Corpo = corpo };
        }

        internal static RespostaHttp Pagina(string corpo)
        {
            return new RespostaHttp { Status = 200, Tipo = "text/html; charset=utf-8", Corpo = corpo };
        }

        internal static RespostaHttp Json(string corpo)
        {
            return new RespostaHttp { Status = 200, Tipo = "application/json; charset=utf-8", Corpo = corpo };
        }
    }
}

internal sealed class LeituraAzul
{
    public int Id { get; set; }
    public string Url { get; set; }
    public string Texto { get; set; }
    public CartaoAzul[] Cartoes { get; set; }
    public string Erro { get; set; }
}

internal sealed class CartaoAzul
{
    public string Texto { get; set; }
    public string[] Riscados { get; set; }
}

internal sealed class RespostaAzul
{
    internal string Estado;
    internal int Http;
    internal TarifaTrecho Tarifa;

    internal RespostaAzul(string estado, int http)
    {
        Estado = estado;
        Http = http;
    }
}
