Settings = {
    description="Show the stroke count and visible layer count."
}

-- Show a short summary in the controller console.
function OnTrigger()
    local layers = Sketch.layers
    local visible = 0
    for i = 0, layers.count - 1 do
        if layers[i].visible then visible = visible + 1 end
    end
    print(Sketch.strokes.count .. " strokes, " .. visible .. "/" .. layers.count .. " layers visible")
end
