-- Name layers "Slide 1", "Slide 2", etc. Keep the trigger and backdrop on Main.
-- Slides follow layer order. Show just one to choose the starting slide.
function OnTrigger()
    local layers = Sketch.layers
    local slides = {}
    local current = 0
    local shown = 0
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.name:match("^Slide ") then
            table.insert(slides, layer)
            if layer.visible then
                current = #slides
                shown = shown + 1
            end
        end
    end

    if #slides == 0 then
        print("Name your slide layers Slide 1, Slide 2, etc.")
        return
    end
    local nextSlide = shown == 1 and current % #slides + 1 or 1
    for i, slide in ipairs(slides) do
        if i == nextSlide then slide:Show() else slide:Hide() end
    end
end
