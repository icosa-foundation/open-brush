Settings = {
    description="Arrange layers in a ring and advance them one place."
}

-- Gather pieces into a horizontal ring. Each further touch advances one place.
-- Objects keep their orientation, like the seats of a carousel facing a camera.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    radius = { label = "Radius", type = "float", min = 0.1, max = 10, default = 2 },
    reverse = { label = "Reverse", type = "toggle", default = false },
    seconds = { label = "Seconds", type = "float", min = 0.1, max = 4, default = 0.8 }
}

function OnTrigger()
    local auto = Parameters.layers.count == 0
    local layers = auto and Sketch.layers or Parameters.layers
    local parts, centre = {}, Vector3.zero
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible and (not auto or not layer.hasTriggers) then
            if layer.moving then return end
            table.insert(parts, layer)
            centre = centre + layer.startCenter
        end
    end
    if #parts == 0 then return end
    centre = centre / #parts
    if #parts < 2 then
        print("Orbit needs at least two visible layers.")
        return
    end
    local arc = 2 * math.pi / #parts
    local function point(i)
        return centre + Vector3:New(math.sin(i * arc), 0, -math.cos(i * arc)) * Parameters.radius
    end
    local first = 0
    for i = 0, #parts - 1 do
        if (parts[1].center - point(i)).magnitude < 0.001 then
            first = i + (Parameters.reverse and -1 or 1)
            break
        end
    end
    for i, layer in ipairs(parts) do
        layer:AnimateTo(point(first + i - 1), layer.rotation, Parameters.seconds)
    end
end
