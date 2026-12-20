Settings = {
    description="Draw fine lines between nearby stroke tips."
}

-- Thread neighbouring stroke tips together, even across transformed layers.
-- Each tip connects to its nearest neighbour on another stroke within Reach.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    reach = { label = "Reach", type = "float", min = 0.05, max = 20, default = 2 },
    limit = { label = "Stroke limit", type = "int", min = 2, max = 200, default = 60 },
    ink = { label = "Ink", type = "color", default = Color:New(1, 0.78, 0.37) },
    width = { label = "Line width", type = "float", min = 0.01, max = 0.5, default = 0.03 }
}

function OnTrigger()
    local stars = {}
    local toLocal = Sketch.layers.active.transform.inverse
    local layers = Parameters.layers.count > 0 and Parameters.layers or Sketch.layers
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible then
            local strokes = layer.strokes
            for j = 0, strokes.count - 1 do
                local stroke = strokes[j]
                if #stars >= Parameters.limit * 2 then break end
                if stroke.count > 1 then
                    local tr = toLocal * layer.transform
                    for _, k in ipairs({0, stroke.count - 1}) do
                        local p = (tr * stroke[k]).position
                        table.insert(stars, {p = p, stroke = stroke})
                    end
                end
            end
        end
    end
    local links = 0
    for _, star in ipairs(stars) do
        local best, distance = nil, Parameters.reach
        for _, other in ipairs(stars) do
            if other.stroke ~= star.stroke then
                local d = (star.p - other.p).magnitude
                if d < distance and d > 0.001 then best, distance = other, d end
            end
        end
        if best and best.link ~= star then
            star.link = best
            local thread = Path:New({star.p, best.p})
            thread:SubdivideSegments(6)
            thread:DrawPreview("Ink", Parameters.width, Parameters.ink)
            links = links + 1
        end
    end
    if links == 0 then print("Try increasing Reach or choosing more strokes.") end
end
