![TIA MCP — Inspect. Preview. Change. Verify.](https://raw.githubusercontent.com/Sparkz400/TIA_MCP/main/docs/assets/tia-mcp-banner.svg)

TIA MCP is a Windows [Model Context Protocol](https://modelcontextprotocol.io) server that lets an MCP client inspect and make recoverable changes to offline **TIA Portal V21** projects, with simulation through **PLCSIM Advanced V8** and, behind an off-by-default Host option, online access to real PLCs.

> **Pre-1.0.** Offline tooling is validated in CI; live TIA Portal and PLCSIM runtime qualification is incomplete. Engineering changes act on offline projects and can be recovered from their checkpoints. Online access to a real PLC is off unless the Host is started with `--physical-plc-online`; it acts on the machine at once, cannot be undone from a checkpoint and is not yet qualified on physical hardware. Whoever enables it is responsible for that machine ([real PLCs](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/physical-plc-online.md)). Online access to real drives (reads, parameter writes, RAM-to-ROM, download, upload) has its own option, `--physical-drive-online` ([real drives](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/reference/physical-drive-online.md)).

## Start here

| Page | What it covers |
|---|---|
| [[Getting Started]] | Prerequisites, build, connecting an MCP client, the portable package |
| [[Architecture]] | Host, isolated Siemens workers and portable workflows |
| [[FAQ]] | Common questions about Siemens software, safety, support and licensing |

## Canonical documentation

Classic screen batching now has bounded native evidence from an owned RT Advanced
fixture. Profile-wide, visual and runtime qualification remain open in the release
matrix; see the
[native continuation and limits](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/verification/classic-screen-workflow-draft-20261103.md).

This wiki is an overview. Details, evidence and exact support claims live in the repository:

- [Documentation index](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/README.md)
- [Current status](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/STATUS.md) and [remaining work](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/TODO.md)
- [Engineering workflow](https://github.com/Sparkz400/TIA_MCP/blob/main/docs/guides/engineering-workflows.md): prepare → preview → checkpoint → apply → verify
- [Contributing](https://github.com/Sparkz400/TIA_MCP/blob/main/CONTRIBUTING.md) and [security policy](https://github.com/Sparkz400/TIA_MCP/blob/main/SECURITY.md)

## Get help

- Questions: [Discussions → Q&A](https://github.com/Sparkz400/TIA_MCP/discussions/categories/q-a)
- Bugs and feature requests: [Issues](https://github.com/Sparkz400/TIA_MCP/issues/new/choose)
- Security vulnerabilities: [report privately](https://github.com/Sparkz400/TIA_MCP/security/advisories/new)
