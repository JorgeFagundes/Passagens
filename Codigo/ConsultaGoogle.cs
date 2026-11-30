using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class ConsultaGoogle
{
    internal const int MaximoOpcoesPorPar = 5;
    private static readonly Regex Dados = new Regex(
        @"AF_initDataCallback\(\{\s*key:\s*['""]ds:([01])['""][^{}]*?,\s*data:\s*",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly Regex EnvelopeErro = new Regex(
        @"^\s*,\s*errorHasStatus\s*:\s*true\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly byte[] MoedaReal = { 0x1a, 3, (byte)'B', (byte)'R', (byte)'L' };
    private const string MensagemSemVoos =
        @"(?:Nenhum voo encontrado|Nenhum resultado encontrado|Nenhum voo direto foi encontrado)\.?";
    private static readonly Regex SemVoos = new Regex(
        @">\s*" + MensagemSemVoos + @"\s*<",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly Regex SemVoosNoTexto = new Regex(
        @"^[ \t]*" + MensagemSemVoos + @"[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private const string MarcadorHttp = "\nPASSAGENS_HTTP=";
    private static readonly string CurlWindows = Path.Combine(Environment.SystemDirectory, "curl.exe");

    internal static string Endereco(Pesquisa par, VooGoogle ida = null, VooGoogle volta = null)
    {
        using (var mensagem = new MemoryStream())
        {
            Escrever(mensagem, 8, 28, 16, 2);
            Trecho(mensagem, par.DataIda, par.Origem, par.Destino, ida, par.MaximoEscalas);
            Trecho(mensagem, par.DataVolta, par.Destino, par.Origem, volta, par.MaximoEscalas);
            for (int i = 0; i < par.Adultos; i++) Escrever(mensagem, 64, 1);
            // Cabine econômica, ida e volta e limite padrão de preço do formulário.
            Escrever(mensagem, 72, 1, 112, 1, 130, 1, 11, 8, 255, 255, 255, 255, 255, 255, 255, 255, 255, 1, 152, 1, 1);
            string filtros = Convert.ToBase64String(mensagem.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return "https://www.google.com/travel/flights?tfs=" + filtros + "&hl=pt-BR&gl=BR&curr=BRL";
        }
    }

    private static void Trecho(Stream mensagem, string data, string origem, string destino, VooGoogle voo, int? maximoEscalas)
    {
        using (var trecho = new MemoryStream())
        {
            Campo(trecho, 18, Encoding.ASCII.GetBytes(data));
            if (voo != null)
            {
                foreach (var segmento in voo.Segmentos)
                {
                    using (var conexao = new MemoryStream())
                    {
                        Campo(conexao, 10, Encoding.ASCII.GetBytes(segmento.Origem));
                        Campo(conexao, 18, Encoding.ASCII.GetBytes(segmento.Data));
                        Campo(conexao, 26, Encoding.ASCII.GetBytes(segmento.Destino));
                        Campo(conexao, 42, Encoding.ASCII.GetBytes(segmento.Companhia));
                        Campo(conexao, 50, Encoding.ASCII.GetBytes(segmento.Numero));
                        Campo(trecho, 34, conexao.ToArray());
                    }
                }
            }
            if (maximoEscalas.HasValue) Escrever(trecho, 40, (byte)maximoEscalas.Value);
            Campo(trecho, 106, Aeroporto(origem));
            Campo(trecho, 114, Aeroporto(destino));
            Campo(mensagem, 26, trecho.ToArray());
        }
    }

    private static byte[] Aeroporto(string sigla)
    {
        using (var aeroporto = new MemoryStream())
        {
            Escrever(aeroporto, 8, 1);
            Campo(aeroporto, 18, Encoding.ASCII.GetBytes(sigla));
            return aeroporto.ToArray();
        }
    }

    private static void Campo(Stream mensagem, byte campo, byte[] conteudo)
    {
        mensagem.WriteByte(campo);
        int tamanho = conteudo.Length;
        while (tamanho >= 128)
        {
            mensagem.WriteByte((byte)((tamanho & 127) | 128));
            tamanho >>= 7;
        }
        mensagem.WriteByte((byte)tamanho);
        mensagem.Write(conteudo, 0, conteudo.Length);
    }

    private static void Escrever(Stream mensagem, params byte[] bytes)
    {
        mensagem.Write(bytes, 0, bytes.Length);
    }

    internal static async Task<RespostaGoogle> Buscar(Pesquisa par, CancellationToken cancelar,
        VooGoogle ida = null)
    {
        cancelar.ThrowIfCancellationRequested();
        if (!File.Exists(CurlWindows)) return new RespostaGoogle { Estado = "cliente-indisponivel" };

        // Consulta pública sem cookies, .curlrc ou redirecionamentos.
        var inicio = new ProcessStartInfo {
            FileName = CurlWindows,
            Arguments = "-q --silent --compressed --max-time 18 --max-filesize 8388608 --proto =https " +
                "--write-out \"\\nPASSAGENS_HTTP=%{http_code} %{redirect_url}\" --url \"" + Endereco(par, ida) + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        try
        {
            using (var processo = Process.Start(inicio))
            {
                // A consulta em curso termina no tempo limite do cURL. Parar não inicia outras.
                string saida = await processo.StandardOutput.ReadToEndAsync();
                cancelar.ThrowIfCancellationRequested();
                processo.WaitForExit();
                int pos = saida.LastIndexOf(MarcadorHttp, StringComparison.Ordinal);
                string[] http = pos < 0 ? VazioTexto :
                    saida.Substring(pos + MarcadorHttp.Length).Trim().Split(new[] { ' ' }, 2);
                int status = 0;
                if (http.Length > 0) int.TryParse(http[0], out status);
                if (status == 401 || status == 403 || status == 429 || (http.Length > 1 && EhVerificacao(http[1])))
                    return new RespostaGoogle { Http = status, Estado = "acesso" };
                if (processo.ExitCode == 28)
                    return new RespostaGoogle { Http = status, Estado = "tempo-esgotado" };
                if (processo.ExitCode != 0 || pos < 0)
                    return new RespostaGoogle { Http = status, Estado = "conexao" };
                return status == 200 ? Ler(saida.Substring(0, pos), par, status, ida) :
                    new RespostaGoogle { Http = status, Estado = "http" };
            }
        }
        catch (Win32Exception)
        {
            return new RespostaGoogle { Estado = "cliente-indisponivel" };
        }
    }

    internal static bool EhVerificacao(string endereco)
    {
        return endereco.IndexOf("/sorry/", StringComparison.OrdinalIgnoreCase) >= 0 ||
            endereco.IndexOf("/sgsync", StringComparison.OrdinalIgnoreCase) >= 0 ||
            endereco.IndexOf("consent.google.", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static bool SemVoosVisiveis(string texto)
    {
        return SemVoosNoTexto.IsMatch(texto);
    }

    internal static RespostaGoogle Ler(string pagina, Pesquisa par, int http,
        VooGoogle ida = null)
    {
        var resposta = new RespostaGoogle { Http = http, Estado = "formato" };
        if (pagina.IndexOf("id=\"captcha-form\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
            pagina.IndexOf("Our systems have detected unusual traffic", StringComparison.OrdinalIgnoreCase) >= 0 ||
            pagina.IndexOf("detectaram tráfego incomum", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            resposta.Estado = "acesso";
            return resposta;
        }
        try
        {
            var json = new JavaScriptSerializer();
            object configuracao = null, voos = null;
            foreach (Match trecho in Dados.Matches(pagina))
            {
                int inicio = trecho.Index + trecho.Length;
                int limite = pagina.IndexOf("</script", inicio, StringComparison.OrdinalIgnoreCase);
                int fim = FimDaListaJson(pagina, inicio, limite);
                if (fim < 0) continue;
                object dados = json.DeserializeObject(pagina.Substring(inicio, fim - inicio));
                if (trecho.Groups[1].Value == "0") configuracao = dados;
                else if (EnvelopeErro.IsMatch(pagina.Substring(fim, limite - fim)))
                {
                    resposta.CodigoGoogle = Em(dados, 0) as int?;
                    switch (resposta.CodigoGoogle)
                    {
                        case 7: case 8: case 16:
                            resposta.Estado = "acesso";
                            break;
                        case 13: case 14:
                            resposta.Estado = "google-indisponivel";
                            break;
                        default:
                            resposta.Estado = "erro-google";
                            break;
                    }
                    return resposta;
                }
                else voos = dados;
                if (configuracao != null && voos != null) break;
            }
            if (configuracao == null || voos == null) return resposta;
            if (!ConferePesquisa(configuracao, par, ida))
            {
                resposta.Estado = "filtros-divergentes";
                return resposta;
            }

            LerOpcoes(voos, par, ida, resposta);
            if (resposta.Total.HasValue) resposta.Estado = "pronto";
            else if (SemVoos.IsMatch(pagina))
                resposta.Estado = "sem-voos";
            else resposta.Estado = "sem-tarifa";
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (RegexMatchTimeoutException) { }
        return resposta;
    }

    private static void LerOpcoes(object voos, Pesquisa par, VooGoogle ida, RespostaGoogle resposta)
    {
        bool volta = ida != null;
        var candidatas = new List<OpcaoGoogle>();
        var opcoes = Lista(Em(voos, 2, 0)).Concat(Lista(Em(voos, 3, 0)));
        foreach (var opcao in opcoes)
        {
            decimal preco;
            if (!EhReal(Em(opcao, 1, 1) as string) ||
                !decimal.TryParse(Convert.ToString(Em(opcao, 1, 0, 1), CultureInfo.InvariantCulture),
                    NumberStyles.Number, CultureInfo.InvariantCulture, out preco) ||
                preco <= 0 || !ConfereOpcao(opcao, par, volta))
                continue;
            candidatas.Add(new OpcaoGoogle { Total = preco, Voo = LerVoo(Em(opcao, 0)) });
        }

        // As duas listas do Google podem repetir o mesmo voo. Empates de preço entre voos distintos são válidos.
        resposta.Opcoes = resposta.Opcoes.Concat(candidatas)
            .OrderBy(opcao => opcao.Total)
            .GroupBy(opcao => opcao.Voo.Identidade, StringComparer.Ordinal)
            .Select(grupo => grupo.First())
            .Take(MaximoOpcoesPorPar)
            .ToArray();
        if (resposta.Opcoes.Length == 0) return;
        var melhor = resposta.Opcoes[0];
        resposta.Total = melhor.Total;
        resposta.Voo = melhor.Voo;
    }

    internal static RespostaGoogle LerResultadosCarregados(string[] quadros, Pesquisa par, VooGoogle ida, int http)
    {
        var json = new JavaScriptSerializer();
        foreach (string quadro in (quadros ?? VazioTexto).Reverse())
        {
            try
            {
                var resposta = new RespostaGoogle { Http = http, Estado = "pronto", ViaListaCarregada = true };
                foreach (var item in Lista(json.DeserializeObject(quadro)))
                {
                    if (!Equals(Em(item, 0), "wrb.fr")) continue;
                    string dados = Em(item, 2) as string;
                    if (string.IsNullOrEmpty(dados)) continue;
                    LerOpcoes(json.DeserializeObject(dados), par, ida, resposta);
                }
                if (resposta.Total.HasValue) return resposta;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        return null;
    }

    private static readonly Regex TotalDoResumo = new Regex(
        @"(?im)^[ \t]*R\$\s*([\d.]+(?:,\d{2})?)[ \t]*\r?\n[ \t]*Menor preço total[ \t]*\r?$",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex BeneficioDeBagagem = new Regex(
        @"^(?:(sem) |(?:(?:\d+|uma|duas|três) ))?bagage(?:m|ns) (de mão|despachadas?)(?: (incluíd[ao]s?|grátis|gratuit[ao]s?|cobrad[ao]s? à parte|não incluíd[ao]s?|não permitid[ao]s?))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private const string LinhaDePrecoDaReserva = @"[ \t]*R\$[ \t\u00a0]*(?<preco>[\d.]+(?:,\d{2})?)[ \t]*\r?$";
    private static readonly Regex FornecedorDeReserva = new Regex(
        @"(?im)^Reserve com (?:a |o )?(?<nome>[^\r\n]+?)(?:[ \t\u00a0]*(?:\r?\n[ \t]*)?(?<direta>Companhia aérea))?[ \t]*\r?\n",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PrecoDoFornecedor = new Regex(
        @"\A" + LinhaDePrecoDaReserva, RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex CartaoDaReserva = new Regex(
        @"(?im)^(?:Ocultar opções|Continuar)[ \t]*\r?\n(?<nome>[^\r\n]+)\r?\n" + LinhaDePrecoDaReserva +
        @"\n(?<beneficios>[\s\S]*?)(?=^Continuar[ \t]*\r?$)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex AvisoDeFranquiaDoFornecedor = new Regex(
        @"(?im)^Não há informações sobre a tarifa de bagagem para reservas com ([^\r\n]+)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static ResumoBagagemGoogle LerBagagem(string texto,
        IEnumerable<OfertaBagagemGoogle> ofertas = null, decimal? totalCotado = null)
    {
        const string titulo = "Voos selecionados";
        const string opcoes = "Opções de reserva";
        var resumo = new ResumoBagagemGoogle { Estado = "sem-resumo" };
        int selecionados = texto.IndexOf(titulo, StringComparison.OrdinalIgnoreCase);
        if (selecionados < 0 || texto.IndexOf("Resumo do itinerário", StringComparison.OrdinalIgnoreCase) < 0)
            return resumo;

        var total = TotalDoResumo.Match(texto.Substring(0, selecionados));
        decimal preco;
        if (total.Success && decimal.TryParse(total.Groups[1].Value, NumberStyles.Number,
            CultureInfo.GetCultureInfo("pt-BR"), out preco) && preco > 0) resumo.Total = preco;
        resumo.PrecoOcultado = texto.IndexOf("O preço foi ocultado", StringComparison.OrdinalIgnoreCase) >= 0;

        int reservas = texto.IndexOf(opcoes, selecionados, StringComparison.OrdinalIgnoreCase);
        int inicio = selecionados + titulo.Length;
        string detalhes = reservas > inicio ? texto.Substring(inicio, reservas - inicio) : texto.Substring(inicio);
        var propostas = LerOfertasDeReserva(reservas >= 0 ? texto.Substring(reservas) : "")
            .Concat(ofertas ?? Enumerable.Empty<OfertaBagagemGoogle>())
            .Select(oferta => new { Oferta = oferta, Preco = LerPrecoDaReserva(oferta.Preco) })
            .Where(item => item.Preco.HasValue)
            .ToArray();
        resumo.TemFornecedores = propostas.Any(item => !string.IsNullOrWhiteSpace(item.Oferta.Fornecedor));
        var direta = propostas.Where(item => item.Oferta.ReservaDireta).OrderBy(item => item.Preco).FirstOrDefault();
        if (direta != null)
        {
            resumo.ReservaDireta = true;
            resumo.Total = direta.Preco;
            resumo.Fornecedor = direta.Oferta.Fornecedor;
        }

        var valor = resumo.Total ?? totalCotado;
        var fornecedores = direta != null ? new[] { direta.Oferta.Fornecedor } :
            propostas.Where(item => item.Preco == valor && !string.IsNullOrWhiteSpace(item.Oferta.Fornecedor))
                .Select(item => item.Oferta.Fornecedor).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (fornecedores.Length == 1) resumo.Fornecedor = fornecedores[0];

        var avisos = AvisoDeFranquiaDoFornecedor.Matches(detalhes).Cast<Match>().ToArray();
        resumo.AvisoDoGoogle = string.Join("\n", avisos.Select(aviso => aviso.Value.Trim()));
        var fornecedoresSemFranquia = new HashSet<string>(avisos
            .SelectMany(aviso => Regex.Split(aviso.Groups[1].Value.Trim().TrimEnd('.'), @",\s*|\s+(?:e|ou)\s+")),
            StringComparer.OrdinalIgnoreCase);
        bool resumoAplicavel = fornecedoresSemFranquia.Count == 0 ||
            fornecedores.Any(nome => !fornecedoresSemFranquia.Contains(nome));
        var ida = resumoAplicavel ? resumo.Ida : resumo.IdaDosVoos;
        var volta = resumoAplicavel ? resumo.Volta : resumo.VoltaDosVoos;
        FranquiaGoogle trecho = null;
        foreach (string linha in detalhes.Split('\n'))
        {
            string limpa = Regex.Replace(linha.Trim(), @"\s+", " ");
            if (limpa.Equals("Voo de ida", StringComparison.OrdinalIgnoreCase)) trecho = ida;
            else if (limpa.Equals("Voo de volta", StringComparison.OrdinalIgnoreCase)) trecho = volta;

            bool mao, inclui;
            if (!LerBeneficio(limpa, out mao, out inclui)) continue;
            if (trecho == null)
            {
                ida.Definir(mao, inclui);
                volta.Definir(mao, inclui);
            }
            else trecho.Definir(mao, inclui);
        }
        if (valor.HasValue)
        {
            // Uma tarifa descreve a viagem inteira. As duas franquias vêm do mesmo cartão.
            var selecionada = propostas.Where(item => item.Preco == valor)
                .Select(item => item.Oferta)
                .Where(oferta => !resumo.ReservaDireta ||
                    string.Equals(oferta.Fornecedor, resumo.Fornecedor, StringComparison.OrdinalIgnoreCase))
                .Select(oferta => new { Nome = oferta.Nome, Franquia = LerFranquiaDaOferta(oferta.Texto) })
                .Where(item => item.Franquia.TemDados)
                .OrderByDescending(item => item.Franquia.Completa)
                .ThenByDescending(item => (item.Franquia.Mao == true ? 1 : 0) + (item.Franquia.Despachada == true ? 1 : 0))
                .FirstOrDefault();
            if (selecionada != null && (selecionada.Franquia.Completa || !resumo.FranquiaCompleta))
            {
                var franquia = selecionada.Franquia;
                resumo.Ida.Mao = resumo.Volta.Mao = franquia.Mao;
                resumo.Ida.Despachada = resumo.Volta.Despachada = franquia.Despachada;
                resumo.NomeOferta = selecionada.Nome;
            }
        }
        resumo.Estado = resumo.Ida.TemDados || resumo.Volta.TemDados ? "pronto" : "sem-bagagem";
        return resumo;
    }

    private static IEnumerable<OfertaBagagemGoogle> LerOfertasDeReserva(string texto)
    {
        var fornecedores = FornecedorDeReserva.Matches(texto);
        for (int i = 0; i < fornecedores.Count; i++)
        {
            var cabecalho = fornecedores[i];
            string nome = cabecalho.Groups["nome"].Value.Trim();
            bool direta = cabecalho.Groups["direta"].Success;
            int inicio = cabecalho.Index + cabecalho.Length;
            int fim = i + 1 < fornecedores.Count ? fornecedores[i + 1].Index : texto.Length;
            string bloco = texto.Substring(inicio, fim - inicio);
            var preco = PrecoDoFornecedor.Match(bloco);
            if (preco.Success)
                yield return new OfertaBagagemGoogle {
                    Fornecedor = nome, ReservaDireta = direta, Preco = preco.Groups["preco"].Value
                };

            foreach (Match cartao in CartaoDaReserva.Matches(bloco))
                yield return new OfertaBagagemGoogle {
                    Fornecedor = nome, ReservaDireta = direta, Nome = cartao.Groups["nome"].Value.Trim(),
                    Preco = cartao.Groups["preco"].Value, Texto = cartao.Groups["beneficios"].Value
                };
        }
    }

    private static decimal? LerPrecoDaReserva(string valor)
    {
        decimal preco;
        return decimal.TryParse(valor, NumberStyles.Number, CultureInfo.GetCultureInfo("pt-BR"), out preco) && preco > 0
            ? (decimal?)preco : null;
    }

    private static FranquiaGoogle LerFranquiaDaOferta(string texto)
    {
        var franquia = new FranquiaGoogle();
        foreach (string linha in (texto ?? "").Split('\n'))
        {
            bool mao, inclui;
            if (LerBeneficio(Regex.Replace(linha.Trim(), @"\s+", " "), out mao, out inclui))
                franquia.Definir(mao, inclui);
        }
        return franquia;
    }

    private static bool LerBeneficio(string linha, out bool mao, out bool inclui)
    {
        var bagagem = BeneficioDeBagagem.Match(linha);
        mao = bagagem.Groups[2].Value.Equals("de mão", StringComparison.OrdinalIgnoreCase);
        string beneficio = bagagem.Groups[3].Value;
        inclui = !bagagem.Groups[1].Success && (beneficio.StartsWith("incluíd", StringComparison.OrdinalIgnoreCase) ||
            beneficio.StartsWith("gratuit", StringComparison.OrdinalIgnoreCase) ||
            beneficio.Equals("grátis", StringComparison.OrdinalIgnoreCase));
        return bagagem.Success && (bagagem.Groups[1].Success || bagagem.Groups[3].Success);
    }

    private static int FimDaListaJson(string pagina, int inicio, int limite)
    {
        // O valor de dados termina antes dos metadados e de qualquer callback seguinte.
        if (limite <= inicio || pagina[inicio] != '[') return -1;
        bool emTexto = false;
        int nivel = 0;
        for (int i = inicio; i < limite; i++)
        {
            char caractere = pagina[i];
            if (emTexto && caractere == '\\') { i++; continue; }
            if (caractere == '"') emTexto = !emTexto;
            if (emTexto) continue;
            if (caractere == '[') nivel++;
            else if (caractere == ']' && --nivel == 0) return i + 1;
        }
        return -1;
    }

    private static bool ConferePesquisa(object configuracao, Pesquisa par, VooGoogle ida)
    {
        return ConfereFiltros(Em(configuracao, 1, 1), par, ida);
    }

    internal static bool ConfereResultadosCarregados(string filtros, Pesquisa par, VooGoogle ida)
    {
        if (string.IsNullOrEmpty(filtros)) return false;
        try { return ConfereFiltros(new JavaScriptSerializer().DeserializeObject(filtros), par, ida); }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool ConfereFiltros(object filtros, Pesquisa par, VooGoogle ida)
    {
        var passageiros = Lista(Em(filtros, 6));
        var selecao = Lista(Em(filtros, 13, 0, 8));
        if (ida != null)
        {
            if (!ida.PodeDetalhar || selecao.Length != ida.Segmentos.Length) return false;
            for (int i = 0; i < selecao.Length; i++)
            {
                var s = ida.Segmentos[i];
                if (!Equals(Em(selecao[i], 0), s.Origem) || !Equals(Em(selecao[i], 1), s.Data) ||
                    !Equals(Em(selecao[i], 2), s.Destino) || !Equals(Em(selecao[i], 4), s.Companhia) ||
                    Convert.ToString(Em(selecao[i], 5), CultureInfo.InvariantCulture) != s.Numero)
                    return false;
            }
        }
        else if (selecao.Length != 0) return false;
        return passageiros.Length == 4 && Equals(passageiros[0], par.Adultos) &&
            passageiros.Skip(1).All(n => Equals(n, 0)) && Equals(Em(filtros, 5), 1) &&
            ConfereTrecho(Em(filtros, 13, 0), par.Origem, par.Destino, par.DataIda, par.MaximoEscalas) &&
            ConfereTrecho(Em(filtros, 13, 1), par.Destino, par.Origem, par.DataVolta, par.MaximoEscalas);
    }

    private static bool ConfereTrecho(object trecho, string origem, string destino, string data, int? maximoEscalas)
    {
        return Equals(Em(trecho, 0, 0, 0, 0), origem) &&
            Equals(Em(trecho, 1, 0, 0, 0), destino) && Equals(Em(trecho, 6), data) &&
            (!maximoEscalas.HasValue || Equals(Em(trecho, 3), maximoEscalas.Value + 1));
    }

    private static bool ConfereOpcao(object opcao, Pesquisa par, bool volta)
    {
        var trecho = Em(opcao, 0);
        if (par.MaximoEscalas.HasValue)
        {
            int partes = Lista(Em(trecho, 2)).Length;
            if (partes == 0 || partes - 1 > par.MaximoEscalas.Value) return false;
        }
        return Equals(Em(trecho, 3), volta ? par.Destino : par.Origem) &&
            Equals(Em(trecho, 6), volta ? par.Origem : par.Destino) &&
            Data(Em(trecho, 4)) == (volta ? par.DataVolta : par.DataIda);
    }

    private static VooGoogle LerVoo(object trecho)
    {
        var partes = Lista(Em(trecho, 2));
        var segmentos = partes.Select(p => new SegmentoGoogle {
            Origem = Em(p, 3) as string, Data = Data(Em(p, 20)), Destino = Em(p, 6) as string,
            Companhia = Em(p, 22, 0) as string,
            Numero = Convert.ToString(Em(p, 22, 1), CultureInfo.InvariantCulture)
        }).ToArray();
        var nomes = Lista(Em(trecho, 1)).OfType<string>().Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
        if (nomes.Length == 0)
            nomes = partes.Select(p => Em(p, 22, 3) as string ?? Em(p, 22, 0) as string)
                .Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
        var duracao = Em(trecho, 9) as int?;
        return new VooGoogle {
            Partida = Hora(Em(trecho, 5)),
            Companhias = string.Join(" / ", nomes.Distinct(StringComparer.OrdinalIgnoreCase)),
            Escalas = partes.Length > 0 ? partes.Length - 1 : (int?)null,
            Minutos = duracao > 0 ? duracao : null,
            Segmentos = segmentos
        };
    }

    private static string Data(object valor)
    {
        var campos = Lista(valor);
        if (campos.Length != 3 || campos.Any(n => !(n is int))) return null;
        return string.Format(CultureInfo.InvariantCulture, "{0:0000}-{1:00}-{2:00}", campos);
    }

    private static bool EhReal(string identificadorPreco)
    {
        if (string.IsNullOrEmpty(identificadorPreco)) return false;
        string base64 = identificadorPreco.Replace('-', '+').Replace('_', '/');
        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '=')); }
        catch (FormatException) { return false; }
        for (int i = 0; i <= bytes.Length - MoedaReal.Length; i++)
            if (MoedaReal.SequenceEqual(bytes.Skip(i).Take(MoedaReal.Length))) return true;
        return false;
    }

    private static string Hora(object valor)
    {
        var campos = Lista(valor);
        if (campos.Length == 0 || campos.Length > 2 || !(campos[0] is int)) return null;
        int hora = (int)campos[0];
        int minutos = campos.Length == 2 && campos[1] is int ? (int)campos[1] : 0;
        return hora >= 0 && hora < 24 && minutos >= 0 && minutos < 60
            ? string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", hora, minutos) : null;
    }

    private static readonly string[] VazioTexto = new string[0];
    private static readonly object[] Vazio = new object[0];
    private static object[] Lista(object valor) { return valor as object[] ?? Vazio; }

    private static object Em(object valor, params int[] indices)
    {
        foreach (int indice in indices)
        {
            var itens = Lista(valor);
            if (indice >= itens.Length) return null;
            valor = itens[indice];
        }
        return valor;
    }
}

internal sealed class OfertaBagagemGoogle
{
    public string Fornecedor { get; set; }
    public bool ReservaDireta { get; set; }
    public string Nome { get; set; }
    public string Preco { get; set; }
    public string Texto { get; set; }
}

internal sealed class ResumoBagagemGoogle
{
    internal string Estado;
    internal int Http;
    internal decimal? Total;
    internal bool PrecoOcultado;
    internal bool ReservaDireta;
    internal bool TemFornecedores;
    internal string NomeOferta;
    internal string Fornecedor;
    internal string AvisoDoGoogle;
    internal readonly FranquiaGoogle Ida = new FranquiaGoogle();
    internal readonly FranquiaGoogle Volta = new FranquiaGoogle();
    internal readonly FranquiaGoogle IdaDosVoos = new FranquiaGoogle();
    internal readonly FranquiaGoogle VoltaDosVoos = new FranquiaGoogle();
    internal bool FranquiaCompleta { get { return Ida.Completa && Volta.Completa; } }
    internal bool MostrarResumoDosVoos
    {
        get { return Estado == "sem-bagagem" && (IdaDosVoos.TemDados || VoltaDosVoos.TemDados); }
    }
}

internal sealed class FranquiaGoogle
{
    internal bool? Mao;
    internal bool? Despachada;
    internal bool TemDados { get { return Mao.HasValue || Despachada.HasValue; } }
    internal bool Completa { get { return Mao.HasValue && Despachada.HasValue; } }

    internal void Definir(bool mao, bool inclui)
    {
        if (mao) Mao = inclui;
        else Despachada = inclui;
    }
}

internal sealed class OpcaoGoogle
{
    internal decimal Total;
    internal VooGoogle Voo;
}

internal sealed class RespostaGoogle
{
    internal int Http;
    internal string Estado;
    internal int? CodigoGoogle;
    internal bool ViaNavegador;
    internal bool ViaListaCarregada;
    internal string Diagnostico
    {
        get { return Estado + (CodigoGoogle.HasValue ? "-" + CodigoGoogle.Value : ""); }
    }
    internal decimal? Total;
    internal VooGoogle Voo;
    internal OpcaoGoogle[] Opcoes = new OpcaoGoogle[0];

    internal IEnumerable<OpcaoGoogle> Cotacoes()
    {
        if (Opcoes.Length != 0) return Opcoes;
        return Total.HasValue ? new[] { new OpcaoGoogle { Total = Total.Value, Voo = Voo } } : Opcoes;
    }
}

internal sealed class VooGoogle
{
    internal string Partida;
    internal string Companhias;
    internal int? Escalas;
    internal int? Minutos;
    internal SegmentoGoogle[] Segmentos;

    internal string Identidade
    {
        get
        {
            return PodeDetalhar ? string.Join("|", Segmentos.Select(s =>
                string.Join("/", s.Origem, s.Destino, s.Data, s.Companhia, s.Numero))) :
                string.Join("|", Partida, Companhias, Convert.ToString(Minutos), Convert.ToString(Escalas));
        }
    }

    internal bool PodeDetalhar
    {
        get { return Segmentos != null && Segmentos.Length > 0 && Segmentos.All(s => s.Identificado); }
    }
}

internal sealed class SegmentoGoogle
{
    internal string Origem;
    internal string Data;
    internal string Destino;
    internal string Companhia;
    internal string Numero;

    internal bool Identificado
    {
        get {
            return !string.IsNullOrEmpty(Origem) && !string.IsNullOrEmpty(Data) && !string.IsNullOrEmpty(Destino) &&
                !string.IsNullOrEmpty(Companhia) && !string.IsNullOrEmpty(Numero);
        }
    }
}
