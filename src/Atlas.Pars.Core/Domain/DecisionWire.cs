namespace Atlas.Pars.Core.Domain;

/// <summary>Mapeo único entre el enum de dominio y el código en cable (PERMIT/DENY/CHALLENGE).</summary>
public static class DecisionWire
{
    public static string ToCode(this Decision decision) => decision switch
    {
        Decision.Permit => "PERMIT",
        Decision.Deny => "DENY",
        Decision.Challenge => "CHALLENGE",
        _ => "DENY",
    };

    public static Decision FromCode(string code) => code switch
    {
        "PERMIT" => Decision.Permit,
        "CHALLENGE" => Decision.Challenge,
        _ => Decision.Deny,
    };
}
