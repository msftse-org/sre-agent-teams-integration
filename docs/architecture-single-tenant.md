# Single-tenant architecture

All components and users are in the same Microsoft Entra tenant. The Bot uses
managed identity authentication, and the Function queues SRE investigations and
sends progress and results back to the same Teams conversation.

```mermaid
flowchart LR
    U[Teams user] -->|personal or team message| T[Microsoft Teams]
    T -->|Bot Framework activity| B[Azure Bot Service\nTeams channel]
    B -->|HTTPS + Connector JWT| F[Azure Function\nJWT validation + authorization]
    F -->|durable job| Q[(Storage Queue)]
    F -->|immediate acknowledgement| B
    Q --> W[Queue worker]
    W -->|managed identity + SRE API| S[Azure SRE Agent\nReview / Low]
    S -->|progress and findings| W
    W -->|proactive reply| B
    F --> R[(Thread map + receipts)]
    F --> I[Application Insights]
    MI[Managed identities + RBAC] -.-> B
    MI -.-> F
    MI -.-> S
```

The same-tenant mode keeps the original managed-identity Bot configuration and
does not require the cross-tenant app registration or tenant/user federation.
