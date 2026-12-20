Settings = {
    description="Show one layer at a time in sketch order."
}

-- Cycle through layers in sketch order. Show one layer to choose the starting slide.
-- Layers with triggers stay untouched so the controls remain available.
function OnTrigger()
    local layers = Sketch.layers
    local slides = {}
    local current = 0
    local shown = 0
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if not layer.hasTriggers then
            table.insert(slides, layer)
            if layer.visible then
                current = #slides
                shown = shown + 1
            end
        end
    end

    if #slides == 0 then
        print("Add a layer without a trigger to show slides.")
        return
    end
    local nextSlide = shown == 1 and current % #slides + 1 or 1
    for i, slide in ipairs(slides) do
        if i == nextSlide then slide:Show() else slide:Hide() end
    end
end
