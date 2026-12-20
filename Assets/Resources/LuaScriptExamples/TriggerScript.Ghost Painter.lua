Settings = {
    description="Replay strokes in the order they were painted."
}

-- Watch the drawing reconstruct itself in the order it was painted.
-- Leave Layers empty to replay all visible strokes. Long pauses are compressed.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    seconds = { label = "Replay seconds", type = "float", min = 1, max = 60, default = 10 },
    reverse = { label = "Newest first", type = "toggle", default = false }
}

function OnTrigger()
    local lines = {}
    local layers = Parameters.layers.count > 0 and Parameters.layers or Sketch.layers
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible then
            local strokes = layer.strokes
            for j = 0, strokes.count - 1 do
                local stroke = strokes[j]
                if stroke.count > 1 then table.insert(lines, {stroke = stroke, time = stroke.startTime}) end
            end
        end
    end
    if #lines == 0 then print("Choose a layer with painted strokes.") return end
    table.sort(lines, function(a, b) return a.time < b.time end)
    for _, line in ipairs(lines) do line.stroke:Hide() end

    local start, finished = App.time, 0
    local function lineAt(i)
        return lines[Parameters.reverse and #lines - i + 1 or i].stroke
    end
    local function draw()
        local progress = math.min(1, (App.time - start) / Parameters.seconds) * #lines
        while finished < math.floor(progress) do
            finished = finished + 1
            lineAt(finished):Show()
        end
        if finished == #lines then Timer:Unset(draw) return end
        local stroke = lineAt(finished + 1)
        local count = math.floor(stroke.count * (progress - finished))
        if count >= 2 then
            local prefix = Path:New()
            for i = 0, count - 1 do prefix:Insert(stroke[i]) end
            stroke:PreviewPath(prefix)
        end
    end
    Timer:Set(draw, 0.05, 0.05)
end
