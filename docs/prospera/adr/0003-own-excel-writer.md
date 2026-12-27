# ADR-0003: Write Excel files ourselves

**Status:** Accepted, 2026-12-26

## Context

Prospera's figures can be downloaded as Excel workbooks. That needs tables with bold headings that stay in view, filters, real
dates and amounts, and formulas with a stored result. It needs no charts, merged cells or reading of files.

An .xlsx file is a zip of a few XML parts. .NET has both a zip writer and an XML writer.

| Choice | For | Against |
|---|---|---|
| ClosedXML (MIT) | A comfortable API | Brings the Open XML SDK, a font library and others; holds every cell as an object, in a container with 1 GB |
| Open XML SDK (MIT) | Microsoft's own | Only names the XML elements: the formats, dates and escaping are still ours to write |
| Our own, about 500 lines | No dependency to keep patched; cents become decimal text without floating point; text can't become a formula | We must know the format's rules, and test for them |

## Decision

`src/Prospera.Server/Excel` writes the parts with `System.IO.Compression` and `XmlWriter`. Every export uses it.

## Consequences

- Text is always a text cell. A formula can only come from `Cell.Formula`, which nothing typed or imported may reach.
- The unit tests read the files back by the format's rules. After changing the writer, also open a file in LibreOffice or Excel.
- Files are made in memory. 20,000 transactions make a file of about 1 MB.

## Revisit when

An export needs charts, pivot tables or conditional formats, or Prospera has to read Excel files.
