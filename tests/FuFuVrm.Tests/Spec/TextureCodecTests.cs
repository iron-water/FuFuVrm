using System.Text;

using FuFuVrm;
using FuFuVrm.Animator;
using FuFuVrm.Cli;
using FuFuVrm.Export;
using FuFuVrm.FirstPerson;
using FuFuVrm.Humanoid;
using FuFuVrm.MeshData;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;
using FuFuVrm.Vrma;
using VrmExpression = FuFuVrm.Spec.VrmExpression;

namespace FuFuVrm.Tests.Spec;

/// <summary>
/// L3 image-format coverage: the PNG decoder beyond the original 8-bit RGB/RGBA slice
/// (colour types 0/2/3/4/6, sub-byte and 16-bit depths, PLTE + tRNS, Adam7 interlacing), the
/// managed baseline JPEG decoder (SOF0 / Huffman / YCbCr→RGB), ImageConversion signature
/// auto-detection, and the "unsupported format" rejections (KTX2 / Basis / KTX1 / WebP / GIF / BMP,
/// progressive JPEG).
///
/// Fixtures are authentic encoder output: Pillow PNG and JPEG files, plus a spec-driven PNG writer
/// for 16-bit and Adam7 images (Pillow cannot write those). Each reference RGBA8 buffer below is
/// Pillow's decode of exactly the same bytes (16-bit samples reduced by taking the high byte), so
/// every PNG assertion is an exact byte comparison; JPEG assertions use a per-channel tolerance
/// because the inverse DCT and chroma upsampling rounding differ between decoders (the 4:4:4 /
/// 4:2:2 / 4:2:0 / restart fixtures are each compared with Pillow's decode of that same file).
/// </summary>
internal static class TextureCodecTests
{
    // 3x5 RGBA, colour type 6, bit depth 16, scanline filters 0,1,2,3,4 (spec-driven writer)
    private const string Rgba16Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAMAAAAFEAYAAADQ4YrhAAAAdElEQVR42mNgAIP/QAChIbihgREm7ODQ0HDwIAPD/v319fb2"
        + "jIxMQiZhFbP33v/ocOB/vaPj//9CQsrKJiYuLszfnoYe2bxIkMORsYFRyMTB4fv2/HX3zsbHszAy1gMNaqj/8EFAYPXqq2FM"
        + "jJ8bIsP+MwAAN3800qbb9RYAAAAASUVORK5CYII=";

    // 4x2 8-bit greyscale, colour type 0 (Pillow)
    private const string Gray8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAAAAABawyK/AAAAEklEQVR4nGNgcGj4z8B1Qk4DAA5oAtiQG7rvAAAAAElFTkSu"
        + "QmCC";

    // 2x2 16-bit greyscale, colour type 0 (Pillow I;16)
    private const string Gray16Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAAAAAAHTY67AAAAEklEQVR4nGNgYHBwYGho+P8fAAnHA39QmSLSAAAAAElFTkSu"
        + "QmCC";

    // 4x2 2-bit indexed, colour type 3, PLTE + tRNS (Pillow)
    private const string Palette2Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAQAAAACAgMAAAACxpXwAAAADFBMVEX/AAAA/wAAAP8JCQlccX6GAAAAA3RSTlP/gAB/bWh4"
        + "AAAADElEQVR4nGOQZngCAAE5AQBFZJGbAAAAAElFTkSuQmCC";

    // 4x2 4-bit greyscale, colour type 0, tRNS key = 7 (spec-driven writer)
    private const string Gray4TrnsBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAQAAAACBAAAAACfM8++AAAAAnRSTlMAB+j3WJsAAAAOSURBVHjaY2CsZ/guAAAEBQGIgQLW"
        + "0QAAAABJRU5ErkJggg==";

    // 3x2 RGB, colour type 2, tRNS colour key (10,20,30) (spec-driven writer)
    private const string Rgb8TrnsBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAIAAAASFvFNAAAABnRSTlMACgAUAB7FNin/AAAAGElEQVR42mP4z8DA8J+BS0QO"
        + "hIEcRiZmACx+A3xzSJP+AAAAAElFTkSuQmCC";

    // 4x2 8-bit greyscale+alpha, colour type 4 (Pillow)
    private const string GrayAlpha8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAQAAADVobXoAAAAGklEQVR4nGNg+O/Q0MDwn52B68QJLjk5jf8AOUgGTTnduZwA"
        + "AAAASUVORK5CYII=";

    // 5x5 8-bit RGBA, Adam7 interlaced (spec-driven writer)
    private const string Adam7Rgba8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAUAAAAFCAYAAAH6aBZzAAAAeklEQVR42gFvAJD/AAMHAP8Aywcs4wAD91zLy/eIrwBnBxbx"
        + "AGf3cr0AA38u5Wd/RNfLf1rJADUHC/iZByHqADV/Od6Zf0/QADX3Z8SZ9322AANDF/I1QyLrZ0Mt5JlDON3LQ0PWAAO7Rdg1"
        + "u1DRZ7tbypm7ZsPLu3G8KakyGg7l/2wAAAAASUVORK5CYII=";

    // 3x2 8-bit greyscale, Adam7 interlaced (spec-driven writer)
    private const string Adam7Gray8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAAAAAHPGAlQAAAAEklEQVR42mNgYNjCEMXwX7cdAAqWAsLhRNj3AAAAAElFTkSu"
        + "QmCC";

    // 16x16 baseline JPEG, 4:4:4, quality 90 (Pillow)
    private const string Jpeg444Base64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQ"
        + "ERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQU"
        + "FBQUFBQUFBQUFBQUFBT/wAARCAAQABADAREAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAA"
        + "AgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6"
        + "Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXG"
        + "x8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREA"
        + "AgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5"
        + "OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPE"
        + "xcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD5N8E/Bv8A1f7j9K9alXM+G+I/h94+gPBH"
        + "wb/1f7j9K9ilXP6o4b4j+H3j2nwR8G/9X+4/SvhKVc/yy4b4j+H3j37wX8HVjVWaEKqjJJGABXp/XaeHpyrVpKMIpttuySWr"
        + "bb0SS1bex/VHDXEbbikz/9k=";

    // 16x16 baseline JPEG, 4:2:2, quality 85 (Pillow)
    private const string Jpeg422Base64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAUDBAQEAwUEBAQFBQUGBwwIBwcHBw8LCwkMEQ8SEhEPERETFhwXExQaFRERGCEY"
        + "Gh0dHx8fExciJCIeJBweHx7/2wBDAQUFBQcGBw4ICA4eFBEUHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4e"
        + "Hh4eHh4eHh4eHh4eHh7/wAARCAAQABADASEAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAA"
        + "AgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6"
        + "Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXG"
        + "x8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREA"
        + "AgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5"
        + "OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPE"
        + "xcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDxTw34N+7+6/SvTfDfg37v7r9K9TD1j7Dg"
        + "bPPh1O/8N+Dfu/uv0r0zw54OCqGaMAAZJPavJo4iMFzSdkj8c4Fzz4dT/9k=";

    // 16x16 baseline JPEG, 4:2:0, quality 80 (Pillow)
    private const string Jpeg420Base64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwg"
        + "IyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgo"
        + "KCgoKCgoKCgoKCgoKCj/wAARCAAQABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAA"
        + "AgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6"
        + "Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXG"
        + "x8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREA"
        + "AgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5"
        + "OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPE"
        + "xcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDybRPC/wB35P0r0DRPC/3fk/Su00Twv939"
        + "3+legaL4YAAJQADkk1vSxKSu2Lhbij4feP/Z";

    // 16x16 baseline JPEG, 4:4:4, restart every 2 MCUs (Pillow)
    private const string JpegRestartBase64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQ"
        + "ERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQU"
        + "FBQUFBQUFBQUFBQUFBT/wAARCAAQABADAREAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAA"
        + "AgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6"
        + "Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXG"
        + "x8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREA"
        + "AgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5"
        + "OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPE"
        + "xcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/90ABAAC/9oADAMBAAIRAxEAPwD5N8E/Bv8A1f7j9K9alXM+G+I/"
        + "h94+gPBHwb/1f7j9K9ilXP6o4b4j+H3j/9Dt/BHwb/1f7j9K4qVc/lbhviP4fePfvBfwdWNVZoQqqMkkYAFen9dp4enKtWko"
        + "wim227JJattvRJLVt7H9UcNcRtuKTP/Z";

    // 16x16 greyscale baseline JPEG, 1 component, quality 90 (Pillow)
    private const string JpegGrayBase64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQ"
        + "ERMUFRUVDA8XGBYUGBIUFRT/wAALCAAQABABAREA/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgED"
        + "AwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RF"
        + "RkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJ"
        + "ytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/9oACAEBAAA/APk3wT8G/wDV/uP0r6A8EfBv/V/uP0r2nwR8G/8AV/uP"
        + "0r37wX8HVjVWaEKqjJJGABX/2Q==";

    // 32x16 progressive JPEG (SOF2) — must be rejected (Pillow)
    private const string JpegProgressiveBase64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwg"
        + "IyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgo"
        + "KCgoKCgoKCgoKCgoKCj/wgARCAAQACADASIAAhEBAxEB/8QAFgABAQEAAAAAAAAAAAAAAAAABgQF/8QAFgEBAQEAAAAAAAAA"
        + "AAAAAAAABAIG/9oADAMBAAIQAxAAAAENel1BBK3qar0X/8QAGRAAAwEBAQAAAAAAAAAAAAAAAAIEAQMR/9oACAEBAAEFAkmE"
        + "mElEkOcxzmM4eCz7p//EABkRAAMAAwAAAAAAAAAAAAAAAAAEBQERUf/aAAgBAwEBPwFanoVp56f/xAAbEQACAQUAAAAAAAAA"
        + "AAAAAAAAAwECEhMxYf/aAAgBAgEBPwFLMoxiKJt3PD//xAAWEAEBAQAAAAAAAAAAAAAAAAAQMQD/2gAIAQEABj8CJow//8QA"
        + "GRAAAgMBAAAAAAAAAAAAAAAAAGEBECFx/9oACAEBAAE/IUCbSQJIs6kVcP/aAAwDAQACAAMAAAAQKO//xAAXEQADAQAAAAAA"
        + "AAAAAAAAAAAAASER/9oACAEDAQE/EIKOY4P/xAAcEQABAwUAAAAAAAAAAAAAAAABABFBITFhcbH/2gAIAQIBAT8QpE67ziGz"
        + "bpwv/8QAGxAAAwEAAwEAAAAAAAAAAAAAAAERwSFBUXH/2gAIAQEAAT8QtMl5ktMFpgtMl5kbqvmuvo7XDTxIf//Z";

    // 1x1 Adam7-interlaced RGBA (same fixture TextureTests carried as 'interlaced is unsupported')
    private const string LegacyInterlaced8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAFoEvQfAAAADUlEQVR4nGPgEpHTAAAAzQBlapmEQgAAAABJRU5ErkJggg==";

    // RGBA8 reference: Pillow decode of the same bytes (16-bit samples reduced to the high byte)
    private const string Rgba16Rgba8 =
        "000000FFFF0000FF00FF00800000FFFF4080C0FFFFFFFF0012569ADE807F01FE11223344FF80008000FF12FFFFFF0000"
        + "00FFFF00F00FAA55010203FF";

    // RGBA8 reference: Pillow decode of gray8
    private const string Gray8Rgba8 =
        "000000FF404040FF808080FFFFFFFFFF0A0A0AFFC8C8C8FF1E1E1EFF282828FF";

    // RGBA8 reference: Pillow decode of palette2
    private const string Palette2Rgba8 =
        "FF0000FF00FF00800000FF00090909FF090909FF0000FF0000FF0080FF0000FF";

    // RGBA8 reference: Pillow decode of rgb8_trns
    private const string Rgb8TrnsRgba8 =
        "FF0000FF00FF00FF0A141E000A141E00FF0000FF010203FF";

    // RGBA8 reference: Pillow decode of gray_alpha8
    private const string GrayAlpha8Rgba8 =
        "000000FF4040408080808000FFFFFF070A0A0AC8C8C8C80A1E1E1E1E282828FF";

    // RGBA8 reference: Pillow decode of adam7_rgba8
    private const string Adam7Rgba8Rgba8 =
        "030700FF35070BF8670716F1990721EACB072CE3034317F2354322EB67432DE4994338DDCB4343D6037F2EE5357F39DE"
        + "677F44D7997F4FD0CB7F5AC903BB45D835BB50D167BB5BCA99BB66C3CBBB71BC03F75CCB35F767C467F772BD99F77DB6"
        + "CBF788AF";

    // RGBA8 reference: Pillow decode of adam7_gray8
    private const string Adam7Gray8Rgba8 =
        "000000FF5A5A5AFFB4B4B4FFFFFFFFFF2D2D2DFF878787FF";

    // RGBA8 reference: Pillow decode of jpeg444 (also valid for the restart-marker variant, identical 4:4:4 data)
    private const string Jpeg444Rgba8 =
        "000115FF0F011AFF220021FF330029FF430033FF52013BFF660042FF750049FF880054FF960059FFAA0061FFBB0069FF"
        + "CB0073FFDB017BFFF00183FFFF008AFF00101DFF0F1022FF23112BFF341034FF43103BFF531043FF68104CFF761052FF"
        + "89105DFF981062FFAB106BFFBC1074FFCB107BFFDB1083FFF0108CFFFF1092FF002327FF0F232CFF222335FF33233DFF"
        + "412345FF52234DFF672356FF76235BFF872266FF96226BFFAA2274FFBB227CFFC92385FFDA238DFFEF2396FFFE239BFF"
        + "00342EFF0D3433FF22333BFF323345FF41334CFF523353FF66335CFF753363FF87336EFF963373FFAB337BFFBB3385FF"
        + "C9338CFFDB3393FFEE339CFFFE34A4FF014335FF10433AFF244443FF35434CFF444353FF53445BFF684364FF77436AFF"
        + "894375FF98437AFFAC4483FFBD438CFFCC4393FFDD459CFFF244A5FFFF44ABFF01553DFF105543FF25544CFF365454FF"
        + "43545BFF555462FF68556BFF775472FF89557CFF985483FFAD548CFFBE5494FFCC549BFFDD54A2FFF154ABFFFF54B2FF"
        + "006847FF0F684CFF246755FF34685CFF436765FF54676DFF686775FF76677CFF886786FF96678BFFAB6693FFBB679BFF"
        + "CB67A5FFDC67ADFFF067B5FFFF67BCFF00774FFF0F7754FF24775DFF347766FF43766DFF547675FF68777EFF777684FF"
        + "89778FFF987794FFAD769DFFBC77A6FFCB76ADFFDC76B5FFF077BEFFFF76C4FF008955FF0F895AFF248862FF34896AFF"
        + "438873FF54887BFF688883FF768888FF818590FF958A92FFAB87ADFFBB87ADFFC986B2FFDC86C5FFF08ABCFFFE87CBFF"
        + "00985DFF0F9862FF24986BFF349874FF43987BFF559984FF69998DFF789893FF8B9B98FF9A9B9DFFAE97B3FFBD97B0FF"
        + "CC99A8FFDE97C3FFF195D6FFFF97D2FF00AB65FF0FAB6CFF22AB75FF33AB7DFF41AB85FF52AB8DFF67AB96FF76AB9BFF"
        + "8BA9B1FF97A8B2FFABA8B3FFBCA9BFFFCBA9CEFFDCA9D2FFF2ABD3FFFFACD6FF00BB6EFF0DBB73FF22BB7BFF32BB83FF"
        + "42BC8DFF53BC94FF67BC9DFF76BCA4FF88BAAFFF95B9ADFFAAB9BEFFBCBEBDFFCABFC3FFDABCD6FFEEBAE1FFFEB7F9FF"
        + "01CB75FF10CB7AFF25CB83FF36CC8CFF45CC94FF56CC9CFF6ACCA5FF78CCABFF8BCCB8FF98D1A8FFACCBCDFFBCD1C2FF"
        + "C9D2C1FFD8C9E8FFEECBE1FFFECFD9FF01DD7DFF10DD82FF25DC8AFF36DC94FF43DC9BFF56DDA3FF6BDDACFF7ADCB3FF"
        + "89DDC6FF96DFC1FFA9DDD0FFB8DED3FFC7DAE8FFDBDCF0FFF3E1E1FFFFDCF9FF00EF87FF0FEF8CFF24EF95FF34F09CFF"
        + "43EFA5FF54EFADFF68EFB5FF76EFBAFF88F0BBFF96EED5FFA8EFCFFFB6ECDEFFC8F1E1FFE0F5E2FFF5ECFFFFFDE4F9FF"
        + "01FF8FFF0FFF94FF24FE9DFF36FEA6FF43FEADFF55FFB6FF69FFBFFF78FFC5FF8AFECDFF9BFFD6FFABFFD6FFBBF9F8FF"
        + "CEFFDCFFE4FEFDFFF2F2FCFFF3FF06FF";

    // RGBA8 reference: Pillow decode of jpeg422 (chroma-subsampled, so it has its own reference)
    private const string Jpeg422Rgba8 =
        "070016FF0F001AFF1F0123FF30012BFF410231FF54003BFF650141FF750049FF860353FF95005AFFA70163FFBA006DFF"
        + "CB0073FFDC007BFFEC0182FFF50487FF090C1FFF120F24FF21112CFF331134FF431039FF550F43FF68104CFF780F54FF"
        + "88125CFF981064FFAA116CFFBC1076FFCD0F7BFFDF1084FFEF118CFFF81391FF081E29FF10202DFF202336FF31233DFF"
        + "412242FF55224DFF662253FF76215CFF872465FF96226DFFA82374FFBB227DFFCC2283FFDD228BFFED2393FFF62698FF"
        + "072F2FFF103234FF20323CFF303344FF42334AFF543253FF66345AFF753162FF87346CFF973274FFA8337AFFBB3385FF"
        + "CC328AFFDC3292FFED349AFFF5369EFF094138FF12433DFF224445FF32454CFF454452FF56445CFF684563FF77436AFF"
        + "894574FF99447DFFAA4483FFBC448CFFCE4492FFDE449AFFEF46A3FFF748A7FF08513EFF115443FF22554CFF335554FF"
        + "435559FF565462FF685569FF785372FF88567BFF985483FFAA568AFFBD5594FFCD5499FFDF55A2FFEE56A9FFF759AEFF"
        + "066346FF10664BFF206854FF32685BFF426760FF54666AFF676773FF77657BFF876983FF96678BFFA96893FFBB669DFF"
        + "CB66A2FFDE67ABFFEC68B3FFF56BB8FF09734FFF127654FF23775DFF347765FF44766AFF577573FF69767CFF797584FF"
        + "89778DFF997696FFAB779DFFBE76A6FFCE75ABFFDF75B3FFEF78BCFFF87AC1FF068848FF0F8A51FF1F8A5CFF318A6AFF"
        + "418876FF548782FF668889FF76878FFF898B97FF988A9BFFAA8AA2FFBC89AAFFCB86B3FFDC84BEFFED87C9FFF98BD4FF"
        + "08965AFF129961FF21996CFF339876FF449880FF579787FF699890FF789694FF869997FF96979BFFA997A3FFBD97ACFF"
        + "CF98B8FFE097C2FFF198CEFFF99AD4FF07A76BFF10A971FF20AA77FF31AA7FFF42AA87FF55AA8DFF67AB92FF76A996FF"
        + "87AC9BFF96AAA1FFA9ABA8FFBDACB4FFCFACC0FFE2ADCBFFF0ACD5FFF8ACDAFF06B773FF0FBA78FF20BB81FF31BB87FF"
        + "41BB8CFF55BB93FF66BC99FF76BB9FFF87BDA6FF98BCB0FFAABDBBFFBCBBC3FFCDBACEFFDFBAD9FFEFBBE2FFF6BBE7FF"
        + "08C97AFF11CC7FFF22CE84FF33CE8AFF43CD91FF56CC98FF68CDA3FF78CCABFF86CAB5FF99CBC0FFADCCCEFFBCC8D4FF"
        + "CAC5DBFFDFC7E7FFF0CAEFFFFACDF6FF08DA7FFF11DD84FF21DF89FF32DF90FF43DF96FF56DDA2FF69DDACFF79DAB7FF"
        + "85D9BFFF9ADCCEFFADDEDAFFBCD9DDFFCCD9E1FFE1DEE9FFF3E1EFFFFAE2F0FF07EB89FF11EE8EFF1FF092FF30F09AFF"
        + "41F1A0FF54EFABFF68EFB5FF77ECBFFF86EECBFF9AF0D5FFADF1D8FFBEEFD9FFD0F2DAFFE4F6DCFFEFF6D7FFF0F1D1FF"
        + "09FB95FF11FD99FF22FF9FFF33FFA5FF44FFACFF57FFB4FF69FDBFFF79FCC8FF8AFFD0FF9AFFD5FFAAFFD5FFBBFED2FF"
        + "D0FFCFFFE2FFCBFFE8FFBFFFE3F7B0FF";

    // RGBA8 reference: Pillow decode of jpeg420 (chroma-subsampled, so it has its own reference)
    private const string Jpeg420Rgba8 =
        "000019FF08021EFF1B0327FF2C032DFF3F0134FF51003AFF620242FF710149FF810452FF8F0359FFA20463FFB40469FF"
        + "C60272FFD80178FFE90282FFF40587FF070D23FF101028FF21122FFF321237FF45103CFF580F44FF6A104DFF771153FF"
        + "88125CFF961265FFA9136DFFBB1275FFCE107CFFDF1084FFF1118DFFFA1492FF071D28FF10202DFF212234FF32223CFF"
        + "452042FF581F4AFF6A2053FF78205AFF882263FF96226BFFAA2274FFBB227CFFCE2082FFDF208AFFF02193FFFA2398FF"
        + "052F2DFF0F3132FF20333AFF313340FF443147FF55304FFF683158FF763160FF863369FF953272FFA7337AFFBA3382FF"
        + "CD308BFFDE3091FFEF3299FFF8359EFF054334FF0E4639FF1F4842FF30484AFF434551FF564558FF684661FF77456AFF"
        + "864774FF95477BFFA74784FFB9478CFFCC4594FFDD459AFFEE47A3FFF849A8FF03563AFF0E5841FF1F594AFF305951FF"
        + "435758FF545662FF66576AFF755773FF85597DFF935884FFA6598DFFB85895FFCB569CFFDD56A3FFED58ACFFF75AB1FF"
        + "046542FF0D6847FF1E6A50FF2F695AFF426760FF54666AFF676674FF75667DFF856886FF94678EFFA66897FFB7689FFF"
        + "CA66A6FFDB66ACFFEC68B4FFF76AB9FF05764BFF0E7850FF207959FF317963FF43776BFF567675FF68767FFF777688FF"
        + "867891FF957897FFA778A2FFBA78A8FFCB76AFFFDE75B7FFEF77BEFFF87AC3FF068454FF0F875AFF228863FF33876DFF"
        + "468475FF59837FFF698589FF788492FF8D8BA0FF9686A1FFA684A9FFBB86B2FFCF87B9FFDE83BEFFEF85C5FFFC89CCFF"
        + "089560FF139765FF24996FFF359977FF489581FF5B9589FF6D9595FF7A959CFF8996A6FF9694AAFFA895B1FFBE98BDFF"
        + "D297C3FFE195C6FFF295CCFFFE9BD2FF0AA669FF13A86EFF24AA78FF36A980FF49A68BFF5BA692FF6DA69FFF7CA6A5FF"
        + "8AA7ADFF99A7B4FFADAABDFFC1ADC6FFD3AACAFFE1A7CDFFF4A9D4FFFFADD9FF07B76FFF12B974FF22BA7FFF34BA87FF"
        + "47B791FF59B699FF6CB6A5FF79B7ACFF89BAB6FF99BBBCFFACBDC4FFBFBDCAFFCFB8CCFFDEB6CEFFF1B9D6FFFDBEDBFF"
        + "06CA76FF10CD7DFF20CE86FF33CD8DFF46CA98FF57CA9FFF6ACBACFF78CAB3FF88CDBAFF97CDC0FFA9CEC6FFB7CBC9FF"
        + "C9C9CBFFDCCBD1FFEFCED9FFFBD1DDFF05DA7DFF0EDD82FF1FDF8AFF30DF94FF43DC9CFF56DBA6FF68DBB0FF76DCB7FF"
        + "87DEBEFF94DEC3FFA7DEC9FFB7DECCFFCCDED2FFE1E2DAFFF4E5E0FFFBE6E3FF06EC82FF10EE89FF20F092FF32EF9BFF"
        + "45EDA2FF57ECACFF69ECB6FF77EDBDFF89F0C5FF97F1CBFFA9F0CEFFBAF1D2FFD1F3DAFFE5F7E1FFF1F4E1FFF4EEDEFF"
        + "0DFB8CFF16FD93FF28FE9CFF39FEA6FF4BFCACFF5EFBB6FF70FCBFFF7FFBC5FF8DFDCDFF9CFDD0FFACFCD5FFBFFDD8FF"
        + "D3FEE0FFE6FFE3FFEEF8E0FFEAEED7FF";

    // greyscale JPEG reference: Pillow decode of jpeg_gray, one byte per pixel (R == G == B)
    private const string JpegGrayGray8 =
        "03080E141A20262B32373E444A50575C0D12191F242A31363D42494F545A6166191E252B30363D42484D545A60666D72"
        + "23282F353A40474C53585F656A70777D2E333A40454B52575E636A70757C8388393E454B50565D62696E757B80868D92"
        + "454A51575C62696E747980868C92999E4F545B61666C73787F848B91969CA3A85A5F666C71777E83858E969B9FA7AEB2"
        + "646970767B82898E969BA1A5AAB1B8BD70757C82878D9499A1A4AAB1B7BDC5CA7A7F868C92989FA4AAADB5BDC3C8CED4"
        + "858A91989DA3AAAFB6BBC2C9CDD1D8DE90959CA2A7AEB5BAC1C6CCD1D6DEE6EB9CA1A8AEB3B9C0C5CBD1D6DAE3EDF1EE"
        + "A6ABB2B8BDC4CBD0D6DDE2E6EEF6F3E9";

    private const int Jpeg444Tolerance = 4;
    private const int Jpeg422Tolerance = 16;
    private const int Jpeg420Tolerance = 24;
    private const int JpegGrayTolerance = 2;

    public static void RunAll(Action<string, Action> run)
    {
        run("TX2-01 PNG 16-bit RGBA decode (high-order byte) with scanline filters 0..4", Test_Png16Bit);
        run("TX2-02 PNG grayscale 8-bit / 16-bit decode + grayscale encoder roundtrip", Test_PngGrayscale);
        run("TX2-03 PNG palette (2-bit PLTE+tRNS) and 4-bit grayscale with tRNS key", Test_PngPaletteAndTrns);
        run("TX2-04 PNG grayscale+alpha (colour type 4) and RGB tRNS colour key (colour type 2)", Test_PngGrayAlphaAndRgbKey);
        run("TX2-05 PNG Adam7 interlaced decode (RGBA8 5x5, gray8 3x2, 1x1)", Test_PngAdam7);
        run("TX2-06 JPEG baseline decode: 4:4:4 / 4:2:2 / 4:2:0 / restart markers / grayscale", Test_JpegBaseline);
        run("TX2-07 ImageConversion.Load auto-detects PNG and JPEG (byte[] / span / Stream)", Test_AutoDetect);
        run("TX2-08 KTX2 / Basis / other formats and progressive JPEG are rejected", Test_UnsupportedFormats);
    }

    // ---------- helpers ----------

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static byte[] HexBytes(string hex) => Convert.FromHexString(hex);

    private static void CheckPixel(TextureImage image, int x, int y, byte r, byte g, byte b, byte a, string what)
    {
        var p = image.GetPixel(x, y);
        Check(p.R == r && p.G == g && p.B == b && p.A == a,
            $"{what}: expected ({r},{g},{b},{a}), got ({p.R},{p.G},{p.B},{p.A})");
    }

    /// <summary>Asserts that the action throws exactly <typeparamref name="TException"/>.</summary>
    private static void Expect<TException>(Action action, string what) where TException : Exception
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (ex.GetType() == typeof(TException))
            {
                return;
            }

            throw new Exception($"{what}: expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
        }

        throw new Exception($"{what}: expected {typeof(TException).Name}, but nothing was thrown");
    }

    /// <summary>Asserts the exact exception type and that the message mentions every fragment (case-insensitive).</summary>
    private static void ExpectMessage<TException>(Action action, string what, params string[] fragments)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (ex.GetType() != typeof(TException))
            {
                throw new Exception($"{what}: expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
            }

            foreach (var fragment in fragments)
            {
                Check(ex.Message.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0,
                    $"{what}: message '{ex.Message}' does not contain '{fragment}'");
            }

            return;
        }

        throw new Exception($"{what}: expected {typeof(TException).Name}, but nothing was thrown");
    }

    /// <summary>Max |delta| over R, G, B; also asserts every alpha byte is 255 (JPEG carries no alpha).</summary>
    private static int MaxChannelDiff(byte[] actual, byte[] expected, string what)
    {
        Check(actual.Length == expected.Length,
            $"{what}: pixel buffer length {actual.Length} differs from reference {expected.Length}");
        var max = 0;
        for (var i = 0; i < expected.Length; i += 4)
        {
            Check(actual[i + 3] == 255, $"{what}: alpha at pixel {i / 4} must be 255, got {actual[i + 3]}");
            for (var c = 0; c < 3; c++)
            {
                var delta = Math.Abs(actual[i + c] - expected[i + c]);
                if (delta > max)
                {
                    max = delta;
                }
            }
        }

        return max;
    }

    private static void CheckNearReference(TextureImage image, string referenceHex, int tolerance, string what)
    {
        var diff = MaxChannelDiff(image.Rgba32, HexBytes(referenceHex), what);
        Check(diff <= tolerance, $"{what}: max channel deviation {diff} exceeds tolerance {tolerance}");
    }

    /// <summary>JPEG pixels carry DCT / colour-conversion rounding, so single pixels are compared with a tolerance.</summary>
    private static void CheckPixelNear(TextureImage image, int x, int y, byte r, byte g, byte b, int tolerance, string what)
    {
        var p = image.GetPixel(x, y);
        Check(p.A == 255, $"{what}: alpha must be 255, got {p.A}");
        Check(Math.Abs(p.R - r) <= tolerance && Math.Abs(p.G - g) <= tolerance && Math.Abs(p.B - b) <= tolerance,
            $"{what}: expected ({r},{g},{b}) ±{tolerance}, got ({p.R},{p.G},{p.B})");
    }

    // ---------- TX2-01 : 16-bit PNG ----------

    private static void Test_Png16Bit()
    {
        var png = Convert.FromBase64String(Rgba16Base64);
        Check(png[24] == 16 && png[25] == 6 && png[28] == 0,
            $"fixture must be a non-interlaced 16-bit truecolour+alpha PNG "
            + $"(depth={png[24]} type={png[25]} interlace={png[28]})");

        var image = ImageConversion.Load(png);
        Check(image.Width == 3 && image.Height == 5, $"dimensions: {image.Width}x{image.Height}");
        Check(image.Rgba32.SequenceEqual(HexBytes(Rgba16Rgba8)),
            "16-bit RGBA pixels: " + Convert.ToHexString(image.Rgba32));

        CheckPixel(image, 1, 0, 255, 0, 0, 255, "row 0 (filter None): 0xFFFF,0x0000,0x0000,0xFFFF");
        CheckPixel(image, 2, 0, 0, 255, 0, 128, "row 0: alpha 0x8080 → 128");
        CheckPixel(image, 1, 1, 64, 128, 192, 255, "row 1 (filter Sub): 0x4040,0x8080,0xC0C0");
        CheckPixel(image, 2, 1, 255, 255, 255, 0, "row 1: fully transparent white");
        CheckPixel(image, 0, 2, 0x12, 0x56, 0x9A, 0xDE, "row 2 (filter Up): 0x1234,0x5678,0x9ABC,0xDEF0");
        CheckPixel(image, 1, 2, 0x80, 0x7F, 0x01, 0xFE, "row 2: 0x8000,0x7FFF,0x0101,0xFEFE");
        CheckPixel(image, 0, 3, 255, 128, 0, 128, "row 3 (filter Average): 0xFFFF,0x8000,0x0000,0x8080");
        CheckPixel(image, 1, 3, 0, 255, 0x12, 255, "row 3: 0x0080,0xFF80,0x1234,0xFFFF");
        CheckPixel(image, 2, 4, 1, 2, 3, 255, "row 4 (filter Paeth): 0x0100,0x0200,0x0300,0xFF00");

        Check(PngCodec.Decode(png).Rgba32.SequenceEqual(image.Rgba32),
            "PngCodec.Decode must equal ImageConversion.Load for 16-bit PNG");
    }

    // ---------- TX2-02 : grayscale ----------

    private static void Test_PngGrayscale()
    {
        // 8-bit grayscale (colour type 0) written by Pillow.
        var gray8 = Convert.FromBase64String(Gray8Base64);
        Check(gray8[24] == 8 && gray8[25] == 0, $"fixture must be 8-bit greyscale (depth={gray8[24]} type={gray8[25]})");
        var image = ImageConversion.Load(gray8);
        Check(image.Width == 4 && image.Height == 2, $"greyscale dimensions: {image.Width}x{image.Height}");
        Check(image.Rgba32.SequenceEqual(HexBytes(Gray8Rgba8)), "8-bit greyscale expansion: " + Convert.ToHexString(image.Rgba32));
        CheckPixel(image, 0, 0, 0, 0, 0, 255, "greyscale 0");
        CheckPixel(image, 3, 0, 255, 255, 255, 255, "greyscale 255");
        CheckPixel(image, 1, 1, 200, 200, 200, 255, "greyscale 200");

        // 16-bit grayscale (colour type 0, bit depth 16) written by Pillow as I;16.
        var gray16 = Convert.FromBase64String(Gray16Base64);
        Check(gray16[24] == 16 && gray16[25] == 0, $"fixture must be 16-bit greyscale (depth={gray16[24]} type={gray16[25]})");
        var deep = ImageConversion.Load(gray16);
        Check(deep.Width == 2 && deep.Height == 2, $"16-bit greyscale dimensions: {deep.Width}x{deep.Height}");
        CheckPixel(deep, 0, 0, 0, 0, 0, 255, "16-bit sample 0x0000");
        CheckPixel(deep, 1, 0, 64, 64, 64, 255, "16-bit sample 0x4040 → 64");
        CheckPixel(deep, 0, 1, 128, 128, 128, 255, "16-bit sample 0x8080 → 128");
        CheckPixel(deep, 1, 1, 255, 255, 255, 255, "16-bit sample 0xFFFF → 255");

        // Grayscale encoder: 8-bit colour type 0 for R == G == B, A == 255 images.
        const int width = 3;
        const int height = 2;
        byte[] values = { 0, 17, 119, 255, 200, 64 };
        var grayImage = new TextureImage(width, height);
        for (var i = 0; i < values.Length; i++)
        {
            grayImage.SetPixel(i % width, i / width, values[i], values[i], values[i], 255);
        }

        var encoded = PngCodec.EncodeGrayscale(grayImage);
        Check(PngCodec.HasPngSignature(encoded), "encoded grayscale PNG signature");
        Check(encoded[24] == 8 && encoded[25] == 0 && encoded[28] == 0,
            $"grayscale encoding must be 8-bit colour type 0 non-interlaced, got depth={encoded[24]} type={encoded[25]} interlace={encoded[28]}");
        Check(ImageConversion.SaveGrayscalePng(grayImage).SequenceEqual(encoded),
            "ImageConversion.SaveGrayscalePng delegates to PngCodec.EncodeGrayscale");
        Check(PngCodec.Encode(grayImage)[25] == 6, "PngCodec.Encode still writes RGBA (colour type 6)");

        var back = PngCodec.Decode(encoded);
        Check(back.Width == width && back.Height == height, $"greyscale roundtrip dimensions: {back.Width}x{back.Height}");
        for (var i = 0; i < values.Length; i++)
        {
            CheckPixel(back, i % width, i / width, values[i], values[i], values[i], 255, $"greyscale roundtrip pixel {i}");
        }

        var colour = new TextureImage(1, 1);
        colour.SetPixel(0, 0, 1, 2, 3, 255);
        Expect<ArgumentException>(() => PngCodec.EncodeGrayscale(colour), "EncodeGrayscale rejects a colour pixel");

        var translucent = new TextureImage(1, 1);
        translucent.SetPixel(0, 0, 9, 9, 9, 254);
        Expect<ArgumentException>(() => PngCodec.EncodeGrayscale(translucent), "EncodeGrayscale rejects alpha != 255");
    }

    // ---------- TX2-03 : palette + sub-byte tRNS ----------

    private static void Test_PngPaletteAndTrns()
    {
        // 2-bit indexed PNG: Pillow wrote PLTE (4 entries) and tRNS (3 alpha values: 255, 128, 0).
        var palette = Convert.FromBase64String(Palette2Base64);
        Check(palette[24] == 2 && palette[25] == 3,
            $"fixture must be a 2-bit indexed PNG (depth={palette[24]} type={palette[25]})");
        var image = ImageConversion.Load(palette);
        Check(image.Width == 4 && image.Height == 2, $"palette dimensions: {image.Width}x{image.Height}");
        Check(image.Rgba32.SequenceEqual(HexBytes(Palette2Rgba8)), "palette pixels: " + Convert.ToHexString(image.Rgba32));
        CheckPixel(image, 0, 0, 255, 0, 0, 255, "palette index 0 (opaque red)");
        CheckPixel(image, 1, 0, 0, 255, 0, 128, "palette index 1 (tRNS alpha 128)");
        CheckPixel(image, 2, 0, 0, 0, 255, 0, "palette index 2 (tRNS alpha 0)");
        CheckPixel(image, 3, 0, 9, 9, 9, 255, "palette index 3 (no tRNS entry → opaque)");
        CheckPixel(image, 0, 1, 9, 9, 9, 255, "row 1 index 3 (4 indices packed per byte)");
        CheckPixel(image, 2, 1, 0, 255, 0, 128, "row 1 index 1 repeats the tRNS alpha");

        // 4-bit grayscale (colour type 0) with a tRNS grayscale key of 7.
        var gray4 = Convert.FromBase64String(Gray4TrnsBase64);
        Check(gray4[24] == 4 && gray4[25] == 0,
            $"fixture must be a 4-bit greyscale PNG (depth={gray4[24]} type={gray4[25]})");
        var sub = ImageConversion.Load(gray4);
        Check(sub.Width == 4 && sub.Height == 2, $"4-bit greyscale dimensions: {sub.Width}x{sub.Height}");
        CheckPixel(sub, 0, 0, 0, 0, 0, 255, "4-bit sample 0 → 0");
        CheckPixel(sub, 1, 0, 17, 17, 17, 255, "4-bit sample 1 → 17");
        CheckPixel(sub, 2, 0, 119, 119, 119, 0, "4-bit sample 7 → 119, tRNS key → alpha 0");
        CheckPixel(sub, 3, 0, 255, 255, 255, 255, "4-bit sample 15 → 255");
        CheckPixel(sub, 0, 1, 255, 255, 255, 255, "row 1 sample 15");
        CheckPixel(sub, 1, 1, 119, 119, 119, 0, "row 1 sample 7 is transparent too");
        CheckPixel(sub, 2, 1, 17, 17, 17, 255, "row 1 sample 1");
        CheckPixel(sub, 3, 1, 0, 0, 0, 255, "row 1 sample 0");
    }

    // ---------- TX2-04 : gray+alpha and RGB colour key ----------

    private static void Test_PngGrayAlphaAndRgbKey()
    {
        var la = Convert.FromBase64String(GrayAlpha8Base64);
        Check(la[24] == 8 && la[25] == 4,
            $"fixture must be 8-bit greyscale+alpha (depth={la[24]} type={la[25]})");
        var image = ImageConversion.Load(la);
        Check(image.Width == 4 && image.Height == 2, $"greyscale+alpha dimensions: {image.Width}x{image.Height}");
        Check(image.Rgba32.SequenceEqual(HexBytes(GrayAlpha8Rgba8)),
            "greyscale+alpha pixels: " + Convert.ToHexString(image.Rgba32));
        CheckPixel(image, 1, 0, 64, 64, 64, 128, "greyscale+alpha (64,128)");
        CheckPixel(image, 2, 0, 128, 128, 128, 0, "greyscale+alpha (128,0)");
        CheckPixel(image, 3, 0, 255, 255, 255, 7, "greyscale+alpha (255,7)");
        CheckPixel(image, 1, 1, 200, 200, 200, 10, "greyscale+alpha (200,10)");
        CheckPixel(image, 2, 1, 30, 30, 30, 30, "greyscale+alpha (30,30)");

        // 8-bit RGB (colour type 2) with a tRNS colour key of (10,20,30).
        var rgbKey = Convert.FromBase64String(Rgb8TrnsBase64);
        Check(rgbKey[24] == 8 && rgbKey[25] == 2,
            $"fixture must be 8-bit truecolour RGB (depth={rgbKey[24]} type={rgbKey[25]})");
        var rgb = ImageConversion.Load(rgbKey);
        Check(rgb.Rgba32.SequenceEqual(HexBytes(Rgb8TrnsRgba8)), "RGB tRNS key pixels: " + Convert.ToHexString(rgb.Rgba32));
        CheckPixel(rgb, 0, 0, 255, 0, 0, 255, "opaque red");
        CheckPixel(rgb, 2, 0, 10, 20, 30, 0, "RGB colour key (10,20,30) → alpha 0");
        CheckPixel(rgb, 0, 1, 10, 20, 30, 0, "RGB colour key again on row 1");
        CheckPixel(rgb, 1, 1, 255, 0, 0, 255, "red stays opaque");
        CheckPixel(rgb, 2, 1, 1, 2, 3, 255, "non-key colour stays opaque");
    }

    // ---------- TX2-05 : Adam7 ----------

    private static void Test_PngAdam7()
    {
        var rgba = Convert.FromBase64String(Adam7Rgba8Base64);
        Check(rgba[24] == 8 && rgba[25] == 6 && rgba[28] == 1,
            $"fixture must be an Adam7-interlaced 8-bit RGBA PNG "
            + $"(depth={rgba[24]} type={rgba[25]} interlace={rgba[28]})");
        var image = ImageConversion.Load(rgba);
        Check(image.Width == 5 && image.Height == 5, $"Adam7 dimensions: {image.Width}x{image.Height}");
        Check(image.Rgba32.SequenceEqual(HexBytes(Adam7Rgba8Rgba8)), "Adam7 pixels: " + Convert.ToHexString(image.Rgba32));
        CheckPixel(image, 0, 0, 3, 7, 0, 255, "Adam7 (0,0) from pass 1 (1-pixel grid)");
        CheckPixel(image, 1, 0, 0x35, 0x07, 0x0B, 0xF8, "Adam7 (1,0) from pass 6");
        CheckPixel(image, 2, 2, 0x67, 0x7F, 0x44, 0xD7, "Adam7 (2,2) from pass 4 (2x2 grid)");
        CheckPixel(image, 4, 4, 0xCB, 0xF7, 0x88, 0xAF, "Adam7 (4,4) last pixel");

        var gray = Convert.FromBase64String(Adam7Gray8Base64);
        Check(gray[24] == 8 && gray[25] == 0 && gray[28] == 1,
            $"fixture must be Adam7-interlaced 8-bit greyscale (depth={gray[24]} type={gray[25]} interlace={gray[28]})");
        var grayImage = ImageConversion.Load(gray);
        Check(grayImage.Width == 3 && grayImage.Height == 2, $"Adam7 greyscale dimensions: {grayImage.Width}x{grayImage.Height}");
        Check(grayImage.Rgba32.SequenceEqual(HexBytes(Adam7Gray8Rgba8)),
            "Adam7 greyscale pixels: " + Convert.ToHexString(grayImage.Rgba32));

        // 1x1 Adam7 PNG (the fixture TextureTests used as "interlaced is unsupported"): only pass 6 has a pixel.
        var one = ImageConversion.Load(Convert.FromBase64String(LegacyInterlaced8Base64));
        Check(one.Width == 1 && one.Height == 1, $"1x1 Adam7 dimensions: {one.Width}x{one.Height}");
        CheckPixel(one, 0, 0, 0x0A, 0x14, 0x1E, 0x28, "1x1 Adam7 pixel");
    }

    // ---------- TX2-06 : baseline JPEG ----------

    private static void Test_JpegBaseline()
    {
        // 4:4:4 (no subsampling), quality 90 — SOF0 with three 1x1 components.
        var jpeg444 = Convert.FromBase64String(Jpeg444Base64);
        Check(jpeg444[0] == 0xFF && jpeg444[1] == 0xD8 && jpeg444[2] == 0xFF, "fixture must start with SOI + marker");
        var image = ImageConversion.Load(jpeg444);
        Check(image.Width == 16 && image.Height == 16, $"4:4:4 JPEG dimensions: {image.Width}x{image.Height}");
        var diff = MaxChannelDiff(image.Rgba32, HexBytes(Jpeg444Rgba8), "JPEG 4:4:4");
        Check(diff <= Jpeg444Tolerance, $"4:4:4 JPEG max channel deviation {diff} exceeds tolerance {Jpeg444Tolerance}");
        CheckPixelNear(image, 0, 0, 0, 1, 21, Jpeg444Tolerance, "4:4:4 JPEG pixel (0,0)");
        CheckPixelNear(image, 15, 15, 0xF3, 0xFF, 0x06, Jpeg444Tolerance, "4:4:4 JPEG pixel (15,15)");

        Check(JpegCodec.Decode(jpeg444).Rgba32.SequenceEqual(image.Rgba32),
            "JpegCodec.Decode must equal ImageConversion.Load for JPEG");

        // The other variants are compared against their own Pillow decode of the same file: this source
        // image has sharp colour ramps, so chroma subsampling itself moves pixels by 170+ levels and a
        // shared reference would be meaningless. Chroma is upsampled nearest-neighbour here while
        // libjpeg interpolates, hence the per-variant tolerance (measured deviations: 422 = 8, 420 = 14).
        // The restart-marker file encodes the same 4:4:4 data as the first fixture, so it keeps that reference.
        CheckNearReference(ImageConversion.Load(Convert.FromBase64String(JpegRestartBase64)), Jpeg444Rgba8,
            Jpeg444Tolerance, "JPEG 4:4:4 with restart markers (DRI=2)");
        CheckNearReference(ImageConversion.Load(Convert.FromBase64String(Jpeg422Base64)), Jpeg422Rgba8,
            Jpeg422Tolerance, "JPEG 4:2:2");
        CheckNearReference(ImageConversion.Load(Convert.FromBase64String(Jpeg420Base64)), Jpeg420Rgba8,
            Jpeg420Tolerance, "JPEG 4:2:0");

        // Grayscale JPEG: one component, R == G == B, alpha 255.
        var gray = ImageConversion.Load(Convert.FromBase64String(JpegGrayBase64));
        Check(gray.Width == 16 && gray.Height == 16, $"grayscale JPEG dimensions: {gray.Width}x{gray.Height}");
        var reference = HexBytes(JpegGrayGray8);
        Check(reference.Length == 256, $"greyscale JPEG reference length {reference.Length}");
        var maxGray = 0;
        for (var i = 0; i < reference.Length; i++)
        {
            var p = gray.GetPixel(i % 16, i / 16);
            Check(p.R == p.G && p.G == p.B, $"greyscale JPEG pixel {i} must satisfy R == G == B, got ({p.R},{p.G},{p.B})");
            Check(p.A == 255, $"greyscale JPEG pixel {i} alpha must be 255, got {p.A}");
            var delta = Math.Abs(p.R - reference[i]);
            if (delta > maxGray)
            {
                maxGray = delta;
            }
        }

        Check(maxGray <= JpegGrayTolerance, $"greyscale JPEG max deviation {maxGray} exceeds tolerance {JpegGrayTolerance}");
    }

    // ---------- TX2-07 : auto-detection ----------

    private static void Test_AutoDetect()
    {
        var png = Convert.FromBase64String(Gray8Base64);
        var jpeg = Convert.FromBase64String(Jpeg444Base64);

        Check(ImageConversion.DetectFormat(png) == ImageFileFormat.Png, "PNG signature detected");
        Check(ImageConversion.DetectFormat(jpeg) == ImageFileFormat.Jpeg, "JPEG SOI detected");
        Check(ImageConversion.DetectMimeType(png) == "image/png", "PNG mime type");
        Check(ImageConversion.DetectMimeType(jpeg) == "image/jpeg", "JPEG mime type");
        Check(ImageConversion.IsPng(png) && !ImageConversion.IsPng(jpeg), "IsPng separates PNG from JPEG");
        Check(ImageConversion.IsJpeg(jpeg) && !ImageConversion.IsJpeg(png), "IsJpeg separates JPEG from PNG");
        Check(JpegCodec.HasJpegSignature(jpeg) && !JpegCodec.HasJpegSignature(png), "JpegCodec.HasJpegSignature");
        Check(PngCodec.HasPngSignature(png) && !PngCodec.HasPngSignature(jpeg), "PngCodec.HasPngSignature");

        Check(GltfImageMime.IsDecodable(GltfImageMime.Png), "image/png is decodable");
        Check(GltfImageMime.IsDecodable(GltfImageMime.Jpeg), "image/jpeg is decodable");
        Check(!GltfImageMime.IsDecodable(GltfImageMime.Ktx2), "image/ktx2 is not decodable");
        Check(GltfImageMime.Classify(GltfImageMime.Jpeg) == GltfImageKind.Jpeg, "JPEG mime classification");

        // Load(byte[]) / Load(ReadOnlySpan<byte>) / Load(Stream) all resolve the container by signature.
        var pngFromBytes = ImageConversion.Load(png);
        var pngFromStream = ImageConversion.Load(new MemoryStream(png));
        Check(pngFromBytes.Rgba32.SequenceEqual(pngFromStream.Rgba32), "PNG: Stream load equals byte[] load");
        Check(pngFromBytes.Rgba32.SequenceEqual(HexBytes(Gray8Rgba8)), "PNG autodetect pixels");
        Check(ImageConversion.Load(png.AsSpan()).Rgba32.SequenceEqual(pngFromBytes.Rgba32), "PNG: span load equals byte[] load");

        var jpegFromBytes = ImageConversion.Load(jpeg);
        var jpegFromStream = ImageConversion.Load(new MemoryStream(jpeg));
        Check(jpegFromBytes.Width == 16 && jpegFromBytes.Height == 16, "JPEG autodetect dimensions");
        Check(jpegFromBytes.Rgba32.SequenceEqual(jpegFromStream.Rgba32), "JPEG: Stream load equals byte[] load");
        Check(ImageConversion.Load(jpeg.AsSpan()).Rgba32.SequenceEqual(jpegFromBytes.Rgba32), "JPEG: span load equals byte[] load");
        Check(MaxChannelDiff(jpegFromBytes.Rgba32, HexBytes(Jpeg444Rgba8), "JPEG autodetect") <= Jpeg444Tolerance,
            "JPEG autodetect pixels stay within tolerance");

        Expect<ArgumentNullException>(() => ImageConversion.Load((byte[])null!), "Load((byte[])null)");
        Expect<ArgumentNullException>(() => ImageConversion.Load((Stream)null!), "Load((Stream)null)");
    }

    // ---------- TX2-08 : unsupported formats ----------

    private static void Test_UnsupportedFormats()
    {
        // KTX2 identifier (»KTX 20« 0xBB 0D 0A 1A 0A).
        var ktx2 = new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00 };
        Check(ImageConversion.DetectFormat(ktx2) == ImageFileFormat.Ktx2, "KTX2 identifier detected");
        Check(ImageConversion.DetectMimeType(ktx2) == "image/ktx2", "KTX2 mime type");
        ExpectMessage<NotSupportedException>(() => ImageConversion.Load(ktx2), "KTX2 load", "unsupported format", "KTX2");

        // Basis Universal ".basis" file: signature bytes 's','B'.
        var basis = new byte[] { 0x73, 0x42, 0x0D, 0x00, 0x00, 0x00, 0x10, 0x00 };
        Check(ImageConversion.DetectFormat(basis) == ImageFileFormat.Basis, "Basis 'sB' identifier detected");
        ExpectMessage<NotSupportedException>(() => ImageConversion.Load(basis), "Basis load", "unsupported format", "Basis");

        // Other containers that are recognised by name but not decoded.
        var ktx1 = new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x31, 0x31, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
        ExpectMessage<NotSupportedException>(() => ImageConversion.Load(ktx1), "KTX1 load", "unsupported format", "KTX1");
        ExpectMessage<NotSupportedException>(() => ImageConversion.Load(WebpHeader()), "WebP load", "unsupported format", "WebP");
        ExpectMessage<NotSupportedException>(() => ImageConversion.Load(GifHeader()), "GIF load", "unsupported format", "GIF");
        ExpectMessage<NotSupportedException>(
            () => ImageConversion.Load(new byte[] { (byte)'B', (byte)'M', 1, 2, 3, 4 }), "BMP load", "unsupported format", "BMP");

        // Progressive JPEG (SOF2) → NotSupportedException that names the process.
        var progressive = Convert.FromBase64String(JpegProgressiveBase64);
        ExpectMessage<NotSupportedException>(() => ImageConversion.Load(progressive), "progressive JPEG", "Progressive", "SOF2");

        // Malformed JPEG stays inside the documented contract (InvalidDataException, never IndexOutOfRange).
        Expect<InvalidDataException>(() => ImageConversion.Load(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }), "JPEG cut inside the APP0 header");
        var truncated = Convert.FromBase64String(Jpeg444Base64);
        Expect<InvalidDataException>(() => ImageConversion.Load(truncated[..(truncated.Length * 9 / 10)]), "JPEG cut inside entropy-coded data");
        Expect<InvalidDataException>(() => JpegCodec.Decode(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }), "JPEG with SOI + EOI only (no SOF)");
        Expect<InvalidDataException>(() => JpegCodec.Decode(Convert.FromBase64String(Gray8Base64)), "PNG bytes handed to JpegCodec");

        // Data that is no image at all is not "unsupported format": it is unrecognised.
        Expect<InvalidDataException>(() => ImageConversion.Load(Encoding.ASCII.GetBytes("plain text")), "text is not an image");
        Expect<InvalidDataException>(() => ImageConversion.Load(Array.Empty<byte>()), "empty data is not an image");
        Expect<InvalidDataException>(() => PngCodec.Decode(Convert.FromBase64String(Jpeg444Base64)), "JPEG bytes handed to PngCodec");
    }

    private static byte[] WebpHeader() => new byte[]
    {
        (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x24, 0x00, 0x00, 0x00,
        (byte)'W', (byte)'E', (byte)'B', (byte)'P', (byte)'V', (byte)'P', (byte)'8', (byte)' ',
    };

    private static byte[] GifHeader() => new byte[]
    {
        (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x01, 0x00, 0x01, 0x00,
    };
}
