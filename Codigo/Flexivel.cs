using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class Aeroporto
{
    internal string Cidade;
    internal string Nome;
    internal string Codigo;
    internal string Pais;
    internal string[] Siglas;

    internal string Descricao
    {
        get { return Cidade + " · " + Nome + " (" + Codigo + ")"; }
    }
}

internal sealed class CatalogoAeroportos
{
    private readonly Dictionary<string, Aeroporto> escolhas =
        new Dictionary<string, Aeroporto>(StringComparer.OrdinalIgnoreCase);
    internal string[] Sugestoes { get; private set; }

    internal CatalogoAeroportos()
    {
        var aeroportos = new List<Aeroporto>();
        using (var entrada = Inicio.AbrirRecurso("Passagens.Aeroportos.tsv"))
        using (var leitor = new StreamReader(entrada))
        {
            string linha;
            while ((linha = leitor.ReadLine()) != null)
            {
                string[] campos = linha.Split('\t');
                if (campos.Length == 4)
                    aeroportos.Add(new Aeroporto {
                        Codigo = campos[0], Cidade = campos[1], Nome = campos[2],
                        Pais = campos[3], Siglas = new[] { campos[0] }
                    });
            }
        }
        aeroportos.Insert(0, new Aeroporto {
            Codigo = "RIO", Cidade = "Rio de Janeiro", Nome = "Todos os aeroportos",
            Pais = "BR", Siglas = new[] { "GIG", "SDU" }
        });
        aeroportos.Insert(1, new Aeroporto {
            Codigo = "SAO", Cidade = "São Paulo", Nome = "Todos os aeroportos",
            Pais = "BR", Siglas = new[] { "GRU", "CGH" }
        });
        var sugestoes = new List<string>();
        foreach (var aeroporto in aeroportos.OrderBy(a => a.Pais != "BR"))
        {
            escolhas[aeroporto.Codigo] = aeroporto;
            foreach (var texto in new[] {
                aeroporto.Descricao,
                aeroporto.Codigo + " · " + aeroporto.Cidade + " · " + aeroporto.Nome,
                aeroporto.Nome + " · " + aeroporto.Cidade + " (" + aeroporto.Codigo + ")"
            })
            {
                escolhas[texto] = aeroporto;
                escolhas[SemAcento(texto)] = aeroporto;
                sugestoes.Add(texto);
            }
            var cidade = SemAcento(aeroporto.Cidade);
            if (!escolhas.ContainsKey(cidade)) escolhas.Add(cidade, aeroporto);
            if (aeroporto.Pais == "BR" && SemAcento(aeroporto.Descricao) != aeroporto.Descricao)
                sugestoes.Add(SemAcento(aeroporto.Descricao));
        }
        Sugestoes = sugestoes.Distinct().ToArray();
    }

    internal Aeroporto Resolver(string texto)
    {
        Aeroporto resultado;
        return escolhas.TryGetValue((texto ?? "").Trim(), out resultado) ||
            escolhas.TryGetValue(SemAcento((texto ?? "").Trim()), out resultado) ? resultado : null;
    }

    private static string SemAcento(string texto)
    {
        return new string(texto.Normalize(NormalizationForm.FormD)
            .Where(letra => CharUnicodeInfo.GetUnicodeCategory(letra) != UnicodeCategory.NonSpacingMark)
            .ToArray()).Normalize(NormalizationForm.FormC);
    }
}

internal sealed class PeriodoViagem
{
    internal DateTime Ida;
    internal DateTime Volta;
    internal int Dias { get { return (Volta - Ida).Days + 1; } }
}

internal static class PlanejarViagens
{
    internal static List<PeriodoViagem> Datas(DateTime inicio, DateTime fim, int dias, int flex, DateTime primeiraIda)
    {
        if (dias < 1 || flex < 0) throw new ArgumentOutOfRangeException();
        inicio = inicio.Date;
        fim = fim.Date;
        if (primeiraIda.Date > inicio) inicio = primeiraIda.Date;
        var pares = new List<PeriodoViagem>();
        for (var ida = inicio; ida <= fim; ida = ida.AddDays(1))
        {
            for (int duracao = Math.Max(1, dias - flex); duracao <= dias + flex; duracao++)
            {
                var volta = ida.AddDays(duracao - 1);
                if (volta > fim) break;
                pares.Add(new PeriodoViagem { Ida = ida, Volta = volta });
            }
        }
        return pares;
    }
}

internal sealed class TarifaTrecho
{
    private static readonly CultureInfo Brasil = CultureInfo.GetCultureInfo("pt-BR");
    internal decimal Reais;
    internal long Milhas;
    internal long MilhasSemDesconto;
    internal string Partida;
    internal string Chegada;
    internal int DiasAteChegada;

    internal static TarifaTrecho DaOferta(Oferta oferta, bool milhas)
    {
        decimal dinheiro;
        long pontos = 0;
        if (!decimal.TryParse(oferta.reais, NumberStyles.Number, Brasil, out dinheiro) || dinheiro < 0 ||
            (milhas && (!long.TryParse((oferta.milhas ?? "").Replace(".", ""),
                NumberStyles.None, CultureInfo.InvariantCulture, out pontos) || pontos <= 0)) ||
            (!milhas && !string.IsNullOrEmpty(oferta.milhas))) return null;
        return new TarifaTrecho {
            Reais = dinheiro, Milhas = pontos, Partida = oferta.partida, Chegada = oferta.chegada,
            DiasAteChegada = oferta.diasAteChegada
        };
    }

    internal static string Formatar(decimal reais, long milhas)
    {
        string dinheiro = "R$ " + reais.ToString("N2", Brasil);
        return milhas == 0 ? dinheiro : milhas.ToString("N0", Brasil) + " milhas + " + dinheiro;
    }
}

internal sealed class ViagemCotada
{
    internal Pesquisa Pesquisa;
    internal bool Milhas;
    internal TarifaTrecho Ida;
    internal TarifaTrecho Volta;
    internal bool Estimada;
    internal bool Azul;
    internal decimal? TotalGoogle;
    internal VooGoogle IdaGoogle;
    internal VooGoogle VoltaGoogle;
    internal ResumoBagagemGoogle BagagemGoogle;
    internal decimal TotalReais { get { return TotalGoogle ?? (Ida.Reais + Volta.Reais); } }
    internal long TotalMilhas { get { return TotalGoogle.HasValue ? 0 : Ida.Milhas + Volta.Milhas; } }
}
