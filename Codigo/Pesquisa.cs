using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal sealed class Pesquisa
{
    internal string Origem;
    internal string Destino;
    internal DateTime Ida;
    internal DateTime? Volta;
    internal int Adultos;
    internal int? MaximoEscalas;
    internal int Dias { get { return Volta.HasValue ? (Volta.Value - Ida).Days + 1 : 1; } }

    internal string DataIda { get { return Ida.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } }
    internal string DataVolta { get { return Volta.HasValue ? Volta.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : ""; } }

    internal string Endereco(bool milhas)
    {
        var filtros = new Dictionary<string, string> {
            { "origin", Origem }, { "destination", Destino },
            { "outbound", DataIda + "T00:00:00.000Z" },
            { "inbound", Volta.HasValue ? DataVolta + "T00:00:00.000Z" : "null" },
            { "adt", Adultos.ToString(CultureInfo.InvariantCulture) }, { "chd", "0" }, { "inf", "0" },
            { "trip", Volta.HasValue ? "RT" : "OW" }, { "cabin", "Economy" },
            { "sort", "PRICE,asc" }, { "redemption", milhas ? "true" : "false" },
        };
        return "https://www.latamairlines.com/br/pt/oferta-voos?" +
            string.Join("&", filtros.Select(filtro => filtro.Key + "=" + Uri.EscapeDataString(filtro.Value)));
    }

    internal object ParaLeitura()
    {
        return new {
            origem = Origem, destino = Destino, ida = DataIda, volta = DataVolta,
            adultos = Adultos.ToString(CultureInfo.InvariantCulture),
        };
    }
}
