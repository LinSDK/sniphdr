// sniphdr_avif.dll: one function between SnipHDR and libavif, so the C# side never has to mirror libavif's
// structs (their layout changes between versions). Input: HDR10 pixels (10-bit RGB, BT.2020, PQ, full range).
// Output: an AVIF file in memory, tagged BT.2020 / PQ with content light levels, so viewers show it as HDR.
#include <stdlib.h>
#include <string.h>
#include <avif/avif.h>

#define EXPORT __declspec(dllexport)

// Returns 0 on success; otherwise an avifResult code (or -1 for bad arguments). Free *data with sniphdr_avif_free.
EXPORT int sniphdr_avif_encode(const uint16_t *rgb10, uint32_t width, uint32_t height,
                               uint16_t maxCll, uint16_t maxFall, int quality, int layout, int speed, int threads,
                               uint8_t **data, size_t *size)
{
    if (!rgb10 || !width || !height || !data || !size)
        return -1;
    *data = NULL;
    *size = 0;

    // layout 0: YUV 4:4:4 (keeps text and UI edges sharp), 1: RGB stored directly (identity matrix, 4:4:4),
    // 2: YUV 4:2:0 (AV1 Main profile: the most widely decoded, colour at half resolution).
    avifImage *image = avifImageCreate(width, height, 10, layout == 2 ? AVIF_PIXEL_FORMAT_YUV420 : AVIF_PIXEL_FORMAT_YUV444);
    if (!image)
        return AVIF_RESULT_OUT_OF_MEMORY;
    image->colorPrimaries = AVIF_COLOR_PRIMARIES_BT2020;
    image->transferCharacteristics = AVIF_TRANSFER_CHARACTERISTICS_PQ;
    image->matrixCoefficients = layout == 1 ? AVIF_MATRIX_COEFFICIENTS_IDENTITY : AVIF_MATRIX_COEFFICIENTS_BT2020_NCL;
    image->yuvRange = AVIF_RANGE_FULL;
    image->clli.maxCLL = maxCll;
    image->clli.maxPALL = maxFall;

    avifRGBImage rgb;
    avifRGBImageSetDefaults(&rgb, image);
    rgb.format = AVIF_RGB_FORMAT_RGB;
    rgb.depth = 10;
    rgb.pixels = (uint8_t *)rgb10;
    rgb.rowBytes = width * 3 * sizeof(uint16_t);

    avifResult result = avifImageRGBToYUV(image, &rgb);
    if (result == AVIF_RESULT_OK)
    {
        avifEncoder *encoder = avifEncoderCreate();
        if (!encoder)
            result = AVIF_RESULT_OUT_OF_MEMORY;
        else
        {
            encoder->quality = quality;
            encoder->qualityAlpha = AVIF_QUALITY_LOSSLESS;
            encoder->speed = speed;
            encoder->maxThreads = threads > 0 ? threads : 1;
            avifRWData output = AVIF_DATA_EMPTY;
            result = avifEncoderWrite(encoder, image, &output);
            if (result == AVIF_RESULT_OK)
            {
                *data = (uint8_t *)malloc(output.size);
                if (*data)
                {
                    memcpy(*data, output.data, output.size);
                    *size = output.size;
                }
                else
                    result = AVIF_RESULT_OUT_OF_MEMORY;
            }

            avifRWDataFree(&output);
            avifEncoderDestroy(encoder);
        }
    }

    avifImageDestroy(image);
    return (int)result;
}

EXPORT void sniphdr_avif_free(uint8_t *data) { free(data); }

// For checks: decodes an AVIF to 10-bit RGB and reports how it is tagged. Free *rgb10 with sniphdr_avif_free.
EXPORT int sniphdr_avif_decode(const uint8_t *file, size_t fileSize, uint16_t **rgb10, uint32_t *width, uint32_t *height,
                               int *depth, int *primaries, int *transfer, int *matrix, int *fullRange,
                               int *maxCll, int *maxFall, int *yuvFormat)
{
    *rgb10 = NULL;
    avifDecoder *decoder = avifDecoderCreate();
    if (!decoder)
        return AVIF_RESULT_OUT_OF_MEMORY;
    avifImage *image = avifImageCreateEmpty();
    avifResult result = avifDecoderReadMemory(decoder, image, file, fileSize);
    if (result == AVIF_RESULT_OK)
    {
        *width = image->width;
        *height = image->height;
        *depth = (int)image->depth;
        *primaries = image->colorPrimaries;
        *transfer = image->transferCharacteristics;
        *matrix = image->matrixCoefficients;
        *fullRange = image->yuvRange == AVIF_RANGE_FULL;
        *maxCll = image->clli.maxCLL;
        *maxFall = image->clli.maxPALL;
        *yuvFormat = image->yuvFormat;

        avifRGBImage rgb;
        avifRGBImageSetDefaults(&rgb, image);
        rgb.format = AVIF_RGB_FORMAT_RGB;
        rgb.depth = 10;
        rgb.rowBytes = image->width * 3 * sizeof(uint16_t);
        rgb.pixels = (uint8_t *)malloc((size_t)rgb.rowBytes * image->height);
        if (!rgb.pixels)
            result = AVIF_RESULT_OUT_OF_MEMORY;
        else if ((result = avifImageYUVToRGB(image, &rgb)) == AVIF_RESULT_OK)
            *rgb10 = (uint16_t *)rgb.pixels;
        else
            free(rgb.pixels);
    }

    avifImageDestroy(image);
    avifDecoderDestroy(decoder);
    return (int)result;
}

// libavif's version and codecs, for logs.
EXPORT const char *sniphdr_avif_version(void) { return avifVersion(); }
