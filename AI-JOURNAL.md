# AI-JOURNAL — Atlas-PARS

> Cómo usé IA en esta prueba. Honesto, con los aciertos y los tropiezos.
> Filosofía: la IA es bisturí, no cajero. Yo decido, la IA acelera.
>
> NOTA: este journal documenta colaboración real. Revísalo y ajusta cualquier matiz
> antes de entregar — debes poder defender cada línea sin IA presente.

---

## 1. Inventario de herramientas IA y dónde las usé

| Herramienta | Uso en esta prueba | Dónde |
|---|---|---|
| **Claude Code (Opus)** | Pair de arquitectura: drafting de ADRs, research de buenas prácticas, scaffolding del repo, redacción de docs | Todo el flujo de diseño |
| **Web search (vía Claude)** | Validar decisiones contra estado de industria 2026 (OPA, Cedar, RLS, KMS) | Revisión de ADRs |
| **(Por completar al codificar)** | Generación de boilerplate .NET, Rego, Bicep/CDK, tests | Fase de implementación |

Lo que **NO** delegué: la elección final de cada decisión arquitectónica, el recorte de alcance,
y la preparación de la defensa. La IA propuso; yo decidí.

---

## 2. Tres prompts que diseñé (y por qué así)

### Prompt 1 — Encuadre del rol y de la rúbrica antes de cualquier output

> *"Léete la prueba y la rúbrica antes de proponer nada. Encuádrate como CTO senior: prioriza por
> dónde dan los puntos (infra, seguridad, arquitectura), dime explícitamente qué NO vale la pena
> hacer y por qué, y respeta la restricción dura de .NET 8 — no arrastres mi stack habitual. No
> quiero features, quiero criterio."*

**Por qué así**: un senior lee la rúbrica antes de codificar. Quería que la IA priorizara por peso
(Infra + Seguridad + Arquitectura = 53% del puntaje) y que me dijera qué recortar — "saber decir
no a lo innecesario" es un criterio explícito de la rúbrica. La restricción de .NET 8 fue clave:
domino AWS y la IA tendía a arrastrar mis defaults; la corté desde el primer output. Esto produjo
la sección "qué NO construyo" del README, no una lista de features de relleno.

### Prompt 2 — Búscame el error, no la razón (validación adversarial)

> *"No me des la razón. Contrasta mis ADRs contra fuentes actuales (tu conocimiento tiene fecha de
> corte) y dime dónde estoy equivocada o desactualizada, no dónde acerté. Lista los hallazgos por
> severidad y qué debo revisar yo — tú propones, yo valido."*

**Por qué así**: no quería un asistente complaciente. La IA tiene fecha de corte, así que le exigí
contrastar mis ADRs con fuentes actuales y decirme dónde estaba desactualizada, no dónde tenía
razón. Eso destapó la transición de gobernanza de OPA (Apple, ago 2025) que mi draft ignoraba, y
corrigió una latencia de KMS que yo había subestimado (ver §5). El "tú propones, yo valido"
mantiene el criterio en mí, no en la IA.

### Prompt 3 — Exigir opciones con trade-offs, no una respuesta cerrada

> *"No me des una sola respuesta para [la decisión técnica]. Dame 2-3 caminos viables con sus
> trade-offs (costo, performance, riesgo, mantenibilidad), una recomendación argumentada y por
> qué descartar los otros. La decisión la tomo yo; explícalo como para defenderlo sin IA."*

**Por qué así**: cuando no domino un detalle al nivel necesario, un CTO senior no pide "la
respuesta" — pide el **espacio de decisión**. Forzar alternativas con trade-offs me deja a mí el
criterio (no a la IA) y me obliga a entender el porqué de cada opción. Es un prompt cuestionable
por diseño: obliga a la IA a defender y a descartar, no a entregar una caja negra. Así decidí, por
ejemplo, **mantener OPA sobre Cedar** pese a que Cedar es 42-80× más rápido: el bonus de "explain"
y la madurez del ecosistema .NET pesaron más para este PoC (ver ADR-0001). Una caja negra no se
defiende en una sustentación; un trade-off elegido conscientemente, sí.

---

## 3. Dos (o más) sugerencias de la IA que rechacé

### Rechazo 1 — La IA minimizó el riesgo de gobernanza de OPA

El primer draft del ADR-0001 presentaba OPA como "8 años de madurez, decisión segura", sin
mencionar que en agosto 2025 Apple contrató a los mantenedores y Styra sunset sus ofertas
enterprise. **Lo rechacé** porque un ADR que omite el riesgo de gobernanza es un ADR incompleto
que el evaluador desmonta en 30 segundos. Forcé que el ADR reconozca el riesgo y documente un
re-evaluation trigger. Mantuve OPA, pero por razones operativas honestas (el bonus depende de
su trace), no por "es maduro".

### Rechazo 2 — La IA inventó una latencia de KMS optimista

El draft afirmaba "KMS Sign tarda 3-8 ms". La búsqueda en fuentes AWS reveló que ECC_NIST_P256
en KMS reporta 30-100+ ms en P99. **Rechacé el número inventado** y exigí el dato real, aunque
complicara mi budget de P95<150ms. Prefiero defender un número honesto que uno cómodo: en la
sustentación, un P95 inflado se cae con una sola pregunta.

### Rechazo 3 — La IA quería re-escribir 600 líneas por warnings de lint cosméticos

Ante warnings de markdownlint (estilo de tablas), la IA iba a reformatear todos los ADRs.
**Lo rechacé**: configuré un `.markdownlint.jsonc` documentando el estilo del proyecto. Configurar
el linter es más senior que pelearse con él archivo por archivo.

---

## 4. Un momento donde la IA me ahorró tiempo real (cuantificado)

**Scaffolding + estructura de ADRs**: redactar 4 ADRs en formato Nygard con secciones completas
(contexto, alternativas, consecuencias, verificación, referencias) + la estructura completa del
repo + 4 docs esqueleto (ARCHITECTURE C4, THREAT-MODEL STRIDE, RUNBOOK, COSTS) me habría tomado
**~6-8 horas escribiendo a mano**. Con la IA como draft generator + mi revisión crítica, fue
**~2 horas**. Ahorro: **~5 horas**, que reinvertí en el threat model y la preparación de defensa.

Importante: el ahorro vino de la **estructura y redacción**, no de las decisiones. Las decisiones
las tomé yo; la IA aceleró ponerlas en prosa defendible.

---

## 5. Un momento donde la IA me llevó por el camino equivocado (y cómo lo detecté)

Ver §3 Rechazo 1 en detalle. La IA, al drafterar el ADR-0001, me dio un análisis técnicamente
correcto pero **temporalmente desactualizado**: presentaba OPA como la opción de bajo riesgo sin
el contexto de gobernanza 2025. Si lo hubiera aceptado, habría entrado a la sustentación con un
ADR que un arquitecto senior derriba preguntando "¿sabías que Apple compró a los mantenedores?".

**Cómo lo detecté**: no confié en el conocimiento estático de la IA para una decisión sensible
al tiempo. Le pedí explícitamente que **buscara fuentes actuales**. La búsqueda destapó la noticia.
Lección: para decisiones que dependen del "estado del arte HOY", la IA sin búsqueda es un riesgo;
su conocimiento tiene fecha de corte.

---

## 6. Opinión honesta: ¿qué NO debe delegarse a la IA en este rol?

1. **La decisión final y su justificación.** La IA genera opciones brillantes y opciones malas con
   la misma confianza. Distinguirlas es el trabajo. El "por qué" de un ADR es mío; si lo delego,
   no lo puedo defender.

2. **El recorte de alcance.** Saber qué NO construir (frontend, mensajería, multi-region) es juicio
   de negocio + tiempo + riesgo. La IA tiende a sobre-entregar; el "menos es más" lo pongo yo.

3. **La validación temporal.** La IA tiene fecha de corte de conocimiento. Para crypto, compliance,
   y madurez de proyectos OSS, hay que verificar contra fuentes actuales. Confiar a ciegas es cómo
   terminas defendiendo una decisión basada en información de hace 18 meses.

4. **La responsabilidad.** Si esto fuera producción y una decisión de Atlas autorizara una
   transferencia fraudulenta, la responsabilidad es de quien diseñó, no del modelo. Esa asimetría
   define qué se delega: la ejecución sí, la rendición de cuentas no.

La IA me hizo **más rápida**, no más capaz de defender. La capacidad de defensa vino de entender
cada decisión — y por eso pedí que me explicara lo que no sabía en vez de copiarlo.
