# S28 — Metadata on GreyCard exports

GreyCard exports now carry the source file's metadata for JPEG, PNG,
TIFF 16-bit, TIFF 8-bit, HEIC and UltraHDR. The source is read once by
GreyCard's decoder; the pixels are never inspected for metadata. The
exported pixels are already oriented, cropped and resized, so the
written orientation is always 1.

The default Fujify engine is unchanged and byte-identical.

## What Fujify carried before

`RawPhotoRenderEngine.ExportImageAsync` built the output ICC profile in
`ExportColorProfiles` and embedded it in JPEG (`APP2 ICC_PROFILE`), PNG
(`iCCP`) and TIFF (tag 34675). The author was written as a minimal EXIF
`Artist`/`Software` APP1 segment for JPEG only. Camera EXIF, IPTC and XMP
were copied by a best-effort ExifTool process on JPEG only:

```text
-TagsFromFile <raw> -exif:all -iptc:all -xmp:all -Orientation=1 -n
```

That path carries camera make/model, lens, exposure time, f-number, ISO,
focal length, capture dates, GPS, author and copyright, plus any source
XMP/IPTC. It is not available in the test environment and is still
optional at runtime. PNG, TIFF and HEIC never received camera EXIF from
the old rail; HEIC also ignored the `author` argument.

## What GreyCard carries now

`native/greycard_ffi` keeps the `RawMetadata` returned with the decoded
frame. File exports call GreyCard's `export::write` with
`Metadata::All` instead of `Metadata::None`; that writes the source's
EXIF and an XMP provenance packet around the output ICC profile.

| Field | Source | JPEG | PNG | TIFF16 | TIFF8 | HEIC | UltraHDR |
|---|---|:-:|:-:|:-:|:-:|:-:|:-:|
| Make / Model | rawler | yes | yes | yes | yes | yes | yes |
| Lens make/model/spec | rawler | yes | yes | yes | yes | yes | yes |
| Exposure time, f-number | rawler | yes | yes | yes | yes | yes | yes |
| ISO, exposure bias, program | rawler | yes | yes | yes | yes | yes | yes |
| Focal length, max aperture | rawler | yes | yes | yes | yes | yes | yes |
| Capture / create date, subseconds | rawler | yes* | yes* | yes* | yes* | yes* | yes* |
| GPS (all source tags) | rawler | yes | yes | yes | yes | yes | yes |
| Orientation | rewritten | 1 | 1 | 1 | 1 | 1 | 1 |
| Author (settings override) | settings | yes | yes | yes | yes | yes | yes |
| Copyright | rawler | yes | yes | yes | yes | yes | yes |
| Software | GreyCard | yes | yes | yes | yes | yes | yes |
| Pixel X/Y dimensions | output | yes | yes | yes | yes | yes | yes |
| Output ICC profile | export | yes | yes | yes | yes | nclx sRGB | nclx sRGB |
| XMP provenance | GreyCard | yes | yes | yes | yes | no | UltraHDR XMP |

\* The Canon EOS D60 `.CRW` capture date is read by Fujify's CIFF reader
but not by rawler's metadata; it is the one tested field that is not
carried. X-T4 and Z6 preserve every tested field.

HEIC and UltraHDR are pixel exports (`GC_EXPORT_RGB16`): the native side
supplies the same TIFF EXIF packet through
`gc_export_metadata_packet`, and the C# encoders place it. JPEG gets an
`Exif\0\0` APP1 segment; UltraHDR keeps it when the gain-map APP1/XMP is
added. HEIC gets a standard HEIF `Exif` item: an `infe` entry, an
`iloc` extent in a trailing `mdat`, and a `cdsc` reference from the Exif
item to the primary image. The Windows HEIF decoder opens the result and
Pillow reads the Exif item back.

## ABI

The export descriptor grew two strings, `author` and `copyright`:

```text
GcExportDesc + *const c_char author, *const c_char copyright
C# GcExportDesc + [MarshalAs(LPUTF8Str)] Author, Copyright
GreyCardNative.AbiVersion = 3
GC_ABI_VERSION = 3
```

`gc_export` uses the rights over the source's `Artist`/`Copyright`.
`gc_export_metadata_packet(image, width, height, srgb, author,
copyright, ...)` returns the same TIFF packet to the pixel encoders.

## Tests and measurements

`GreyCardExportMetadataTests` exports the three held-out frames through
GreyCard at long edge 512 and parses each container independently:

- JPEG APP1, PNG `eXIf`, TIFF IFD0/ExifIFD, and the HEIF Exif item
  (`iinf` -> `iloc` -> `mdat`) are read without ExifTool;
- every tested source field is non-empty, orientation is 1, the author
  is the settings' and the embedded ICC is sRGB;
- the old Fujify rail is exported on the same frames for comparison:
  its JPEG carries the author and ICC but no Make, Model or capture
  metadata in this environment. It has no ExifTool; with ExifTool the
  old rail would copy the same fields for JPEG only.

Measured, Release, Windows x64:

| Frame | Formats | GreyCard metadata | Old JPEG metadata |
|---|---|---|---|
| Canon EOS D60 | JPEG, PNG, TIFF16, TIFF8 | Make/Model/lens/exposure/ISO/GPS, orientation 1, ICC | author + ICC only |
| Fujifilm X-T4 | JPEG, PNG, TIFF16, TIFF8 | all tested fields, orientation 1, ICC | author + ICC only |
| Nikon Z6 | JPEG, PNG, TIFF16, TIFF8 | all tested fields, orientation 1, ICC | author + ICC only |
| Canon EOS D60 | UltraHDR | EXIF + hdrgm XMP, orientation 1 | n/a |
| Canon EOS D60 | HEIC | Exif item read by Pillow and Windows | n/a |

Not preserved or changed by design:

- Canon `.CRW` capture date (rawler's CIFF metadata does not expose it);
- camera maker notes, source XMP/IPTC packets and DNG-private tags;
- the source's original orientation value, replaced by 1 because the
  pixels are oriented;
- HEIC has no ICC profile: the encoder writes its sRGB `nclx` colour
  information. The old HEIC rail did the same.
- The source's own XMP is replaced by GreyCard's provenance packet
  (source name, output description, rights).

## Default engine

No Fujify render code changed. The S14 hashes were reproduced by this
step's runs:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```