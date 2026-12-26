using SkiaSharp;
using System.Collections.Frozen;
using System.Text.Json;
using Solace.TileRenderer.Wkb;
using Microsoft.Extensions.Logging;

namespace Solace.TileRenderer;

internal sealed partial class VectorTileRenderer
{
    // Map layers with their JSON string versions
    private static readonly FrozenDictionary<string, RenderLayer> layerStringMapping = new Dictionary<string, RenderLayer>(StringComparer.Ordinal)
    {
        { "RESTRICTED_AREA", RenderLayer.LAYER_RESTRICTED_AREA },
        { "HIGHWAY_MAJOR", RenderLayer.LAYER_HIGHWAY_MAJOR },
        { "HIGHWAY_MINOR", RenderLayer.LAYER_HIGHWAY_MINOR },
        { "HIGHWAY_SERVICE", RenderLayer.LAYER_HIGHWAY_SERVICE },
        { "CYCLE_PATH", RenderLayer.LAYER_CYCLE_PATH },
        { "MOUNTAIN", RenderLayer.LAYER_MOUNTAIN },
        { "SAND", RenderLayer.LAYER_SAND },
        { "PIER", RenderLayer.LAYER_PIER },
        { "FOOTPATH", RenderLayer.LAYER_FOOTPATH },
        { "WATER", RenderLayer.LAYER_WATER },
        { "ATHLETIC_FIELD", RenderLayer.LAYER_ATHLETIC_FIELD },
        { "OPEN_PRIVATE_AREA", RenderLayer.LAYER_OPEN_PRIVATE_AREA },
        { "OPEN_PUBLIC_AREA", RenderLayer.LAYER_OPEN_PUBLIC_AREA },
        { "FOREST", RenderLayer.LAYER_FOREST },
        { "BUILDING", RenderLayer.LAYER_BUILDING },
        { "BASE_BACKGROUND", RenderLayer.LAYER_BASE_BACKGROUND },
        { "_NO_RENDER", RenderLayer.LAYER_NONE }
    }.ToFrozenDictionary();

    // Map layers to their grayscale byte values
    private static ReadOnlySpan<byte> LayerByteValues => [
        (byte)AreaType.BASE_BACKGROUND,
        (byte)AreaType.OPEN_PUBLIC_AREA,
        (byte)AreaType.OPEN_PRIVATE_AREA,
        (byte)AreaType.ATHLETIC_FIELD,
        (byte)AreaType.SAND,
        (byte)AreaType.FOREST,
        (byte)AreaType.WATER,
        (byte)AreaType.PIER,
        (byte)AreaType.MOUNTAIN,
        (byte)AreaType.BUILDING,
        (byte)AreaType.FOOTPATH,
        (byte)AreaType.CYCLE_PATH,
        (byte)AreaType.HIGHWAY_SERVICE,
        (byte)AreaType.HIGHWAY_MINOR,
        (byte)AreaType.HIGHWAY_MAJOR,
        (byte)AreaType.RESTRICTED_AREA,
        (byte)AreaType.BASE_BACKGROUND,
    ];

    private readonly List<string> _tags;
    private readonly Dictionary<string, Dictionary<string, RenderLayer>> _tagsMap;

    private VectorTileRenderer(List<string> tags, Dictionary<string, Dictionary<string, RenderLayer>> tagsMap)
    {
        _tags = tags;
        _tagsMap = tagsMap;
    }

    public static VectorTileRenderer Create(string tagMapJson, ILogger logger)
    {
        List<string> tags = [];
        Dictionary<string, Dictionary<string, RenderLayer>> tagsMap = [with(StringComparer.OrdinalIgnoreCase)];

        LogLoadingTags(logger);

        using (var doc = JsonDocument.Parse(tagMapJson))
        {
            foreach (var tagField in doc.RootElement.EnumerateObject())
            {
                var tagName = tagField.Name;

                tags.Add(tagName);
                tagsMap[tagName] = [with(StringComparer.OrdinalIgnoreCase)];

                foreach (var valueField in tagField.Value.EnumerateObject())
                {
                    var tagValue = valueField.Name;
                    var tagMapping = "_NO_RENDER";

                    if (valueField.Value.ValueKind is JsonValueKind.String)
                    {
                        tagMapping = valueField.Value.GetString() ?? "";
                    }

                    if (layerStringMapping.TryGetValue(tagMapping, out var layer))
                    {
                        tagsMap[tagName][tagValue] = layer;
                    }
                    else
                    {
                        LogUnknownLayerMapping(logger, tagMapping);
                        tagsMap[tagName][tagValue] = RenderLayer.LAYER_NONE;
                    }
                }
            }
        }

        LogLoadedTags(logger);

        return new VectorTileRenderer(tags, tagsMap);
    }

    public async Task RenderAsync(ITileDataSource dataSource, SKCanvas canvas, int tileX, int tileY, int zoom, ILogger logger, CancellationToken cancellationToken = default)
    {
        var tile = new Tile(new Point(tileX, tileY), zoom, 128);

        canvas.Clear(LayerToColor((int)RenderLayer.LAYER_NONE));

        LogLoadingMapData(logger);

        var layers = await dataSource.GetTileAsync(new RenderContext(_tags, _tagsMap), zoom, tileX, tileY, logger, cancellationToken);

        LogRenderingImage(logger);
        using var pathBuilder = new SKPathBuilder();
        using var fillPaint = new SKPaint
        {
            Style = SKPaintStyle.StrokeAndFill,
            StrokeWidth = 2,
            IsAntialias = false,
        };
        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2,
            IsAntialias = false,
        };

        for (var renderLayer = 0; renderLayer < (int)RenderLayer.LAYER_NONE; renderLayer++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var layer = layers[renderLayer];
            if (layer.Count is 0)
            {
                continue;
            }

            var layerColor = LayerToColor(renderLayer);
            fillPaint.Color = layerColor;
            strokePaint.Color = layerColor;

            foreach (var obj in layer)
            {
                obj.Render(canvas, tile, pathBuilder, fillPaint, strokePaint);
            }
        }

        canvas.Flush();
    }

    private static SKColor LayerToColor(int layer)
    {
        var bwColor = LayerByteValues[layer];
        return new SKColor(bwColor, bwColor, bwColor);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading tags")]
    private static partial void LogLoadingTags(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unknown layer mapping '{TagMapping}'")]
    private static partial void LogUnknownLayerMapping(ILogger logger, string TagMapping);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded tags")]
    private static partial void LogLoadedTags(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading map data")]
    private static partial void LogLoadingMapData(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Rendering image")]
    private static partial void LogRenderingImage(ILogger logger);
}
