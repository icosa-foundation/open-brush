Settings = {
    description="Bend strokes in a gust, keeping their roots anchored."
}

-- Pick grass, hair or fabric painted from root to tip. A gust travels
-- through the lines. The first point stays rooted and the tips sway freely.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    seconds = { label = "Gust duration", type = "float", min = 1, max = 12, default = 4 },
    sway = { label = "Tip travel", type = "float", min = -2, max = 2, default = 0.4 },
    limit = { label = "Stroke limit", type = "int", min = 1, max = 64, default = 16 }
}

function OnTrigger()
    local blades = {}
    local layers = Parameters.layers.count > 0 and Parameters.layers or Sketch.layers
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible then
            local strokes = layer.strokes
            for j = 0, strokes.count - 1 do
                local stroke = strokes[j]
                if #blades >= Parameters.limit then break end
                if stroke.count > 1 then
                    local root = stroke[0].position
                    table.insert(blades, {stroke = stroke, seed = root.x * 0.6 + root.z * 0.3})
                end
            end
        end
    end
    local start = App.time
    local function gust()
        local elapsed = App.time - start
        local done = elapsed >= Parameters.seconds
        if done then Timer:Unset(gust) end
        local envelope = math.sin(math.pi * elapsed / Parameters.seconds) * Parameters.sway
        for _, blade in ipairs(blades) do
            local stroke = blade.stroke
            if done then
                stroke:Show()
            else
                local noise = Math:PerlinNoise(blade.seed - elapsed, 0.27)
                local offset = Vector3.right * ((noise * 2 - 0.65) * envelope)
                local bent = Path:New()
                for i = 0, stroke.count - 1 do
                    local t = i / (stroke.count - 1)
                    local point = stroke[i]
                    bent:Insert(Transform:New(point.position + offset * (t * t), point.rotation))
                end
                stroke:PreviewPath(bent)
            end
        end
    end
    Timer:Set(gust, 1 / 12)
end
