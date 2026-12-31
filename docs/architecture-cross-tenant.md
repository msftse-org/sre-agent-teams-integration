# Cross-tenant architecture

Teams users remain in Tenant A. Bot Service, the Function, storage, and the
Azure SRE Agent run in Tenant B. Only explicitly allowlisted Tenant A users may
use the personal-chat bot.

```mermaid
flowchart LR
    subgraph A[tenant A — Microsoft Teams]
        U[Allowlisted Teams user]
        T[Microsoft Teams]
        U --> T
    end
    subgraph B[tenant B — Azure deployment]
        APP[Entra app registration\nAzureADMultipleOrgs]
        BOT[Azure Bot Service\nTeams channel]
        F[Azure Function\nJWT + tenant/user allowlist]
        Q[(Storage Queue)]
        R[(Thread map + receipts)]
        W[Queue worker]
        S[Azure SRE Agent\nReview / Low]
        NSP[Enforced Network Security Perimeter]
        BI[Bot managed identity\nFederated to app]
        FI[Function managed identity\nStorage + SRE roles]
        SI[SRE Agent managed identity\nRead-only resource roles]
        I[Application Insights]
    end
    T -->|Teams activity| BOT
    APP -.->|application identity| BOT
    BOT -->|HTTPS + Connector JWT| F
    F -->|immediate response| BOT
    F -->|durable job| Q
    Q --> W
    W -->|SRE API| S
    W -->|proactive response| BOT
    F --> R
    F --> I
    NSP -.->|network boundary| Q
    BI -.-> BOT
    FI -.-> F
    SI -.-> S
```

Cross-tenant controls are personal-chat scope, explicit tenant/user allowlists,
separate managed identities, federated app authentication, keyless storage, and
no Tenant A Azure deployment.
