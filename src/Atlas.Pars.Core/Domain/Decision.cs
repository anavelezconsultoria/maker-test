namespace Atlas.Pars.Core.Domain;

/// <summary>
/// Resultado de una evaluación de autorización. Los tres son resultados válidos (no errores):
/// PERMIT y DENY son terminales; CHALLENGE requiere step-up antes de re-evaluar.
/// </summary>
public enum Decision
{
    Permit,
    Deny,
    Challenge,
}
