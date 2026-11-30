namespace FirmeCheck.Core;

public static class AltmanZPrimeCalculator
{
    public static AltmanZPrimeResult Calculate(AltmanZPrimeInputs inputs)
    {
        var missingInputs = new List<string>();
        if (!inputs.WorkingCapital.HasValue) missingInputs.Add("capital de lucru");
        if (!inputs.TotalAssets.HasValue) missingInputs.Add("active totale");
        if (!inputs.RetainedEarnings.HasValue) missingInputs.Add("rezultatul reportat");
        if (!inputs.Ebit.HasValue) missingInputs.Add("EBIT");
        if (!inputs.Equity.HasValue) missingInputs.Add("capitaluri proprii");
        if (!inputs.TotalLiabilities.HasValue) missingInputs.Add("datorii totale");
        if (!inputs.Sales.HasValue) missingInputs.Add("cifra de afaceri");

        if (missingInputs.Count > 0)
        {
            return new AltmanZPrimeResult(
                null,
                null,
                $"Nu se poate calcula: lipsesc {string.Join(", ", missingInputs)} din indicatorii ANAF.");
        }

        var totalAssets = inputs.TotalAssets.GetValueOrDefault();
        var totalLiabilities = inputs.TotalLiabilities.GetValueOrDefault();
        if (totalAssets <= 0 || totalLiabilities <= 0)
        {
            return new AltmanZPrimeResult(
                null,
                null,
                "Nu se poate calcula: activele totale și datoriile totale trebuie să fie pozitive.");
        }

        var score = 0.717m * (inputs.WorkingCapital.GetValueOrDefault() / totalAssets)
            + 0.847m * (inputs.RetainedEarnings.GetValueOrDefault() / totalAssets)
            + 3.107m * (inputs.Ebit.GetValueOrDefault() / totalAssets)
            + 0.420m * (inputs.Equity.GetValueOrDefault() / totalLiabilities)
            + 0.998m * (inputs.Sales.GetValueOrDefault() / totalAssets);

        var category = score < 1.23m
            ? "Risc ridicat"
            : score <= 2.90m
                ? "Zonă gri"
                : "Risc redus";

        return new AltmanZPrimeResult(score, category, null);
    }
}
