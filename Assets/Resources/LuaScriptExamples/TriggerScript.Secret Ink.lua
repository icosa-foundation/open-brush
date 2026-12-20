Settings = {
    description="Reveal strokes as you turn your head towards them."
}

-- Turn your head to reveal individual strokes. This uses headset direction,
-- not eye tracking. The full drawing returns at the end of the viewing time.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    angle = { label = "Cone degrees", type = "float", min = 2, max = 75, default = 16 },
    seconds = { label = "Duration", type = "float", min = 1, max = 60, default = 15 }
}

function OnTrigger()
    local marks = {}
    local layers = Parameters.layers.count > 0 and Parameters.layers or Sketch.layers
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible then
            local strokes = layer.strokes
            for j = 0, strokes.count - 1 do
                local stroke = strokes[j]
                if stroke.count > 0 then
                    local mid = stroke[math.floor(stroke.count / 2)]
                    table.insert(marks, {stroke = stroke, pose = layer.transform * mid, visible = true})
                end
            end
        end
    end
    local finish = App.time + Parameters.seconds
    local function look()
        local done = App.time >= finish
        if done then Timer:Unset(look) end
        local toLocal = Sketch.layers.active.transform.inverse
        local eye, forward = Headset.position, Headset.direction
        for _, mark in ipairs(marks) do
            local ray = (toLocal * mark.pose).position - eye
            local show = done or forward:Angle(ray) <= Parameters.angle
            if mark.visible ~= show then
                if show then mark.stroke:Show() else mark.stroke:Hide() end
                mark.visible = show
            end
        end
    end
    Timer:Set(look, 0.1)
end
