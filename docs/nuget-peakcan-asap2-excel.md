# PeakCan.ASAP2.Excel

Excel ↔ A2L skeleton import/export add-on to PeakCan.ASAP2 (`netstandard2.1`, ClosedXML-based).

- `A2lSkeletonService` — Excel → A2L skeleton generation.
- `A2lExcelExporter` — A2L → Excel signal export.

Depends on `PeakCan.ASAP2` (see its readme for the main API surface). Consumption: local feed + conditional ProjectReference — see repository `docs/package-consumers.md`.

Internal use only.
