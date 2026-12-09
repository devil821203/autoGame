extends AnimatedSprite2D

var facing := "down"
var movement_threshold := 4.0
var direction_hysteresis := 0.10
var cell_size := 1

func configure(atlas: Texture2D, definition: Dictionary) -> bool:
	stop()
	sprite_frames = null
	var cell := int(definition.get("cell", 0))
	var walk_frames := int(definition.get("walk_frames", 0))
	var rows: Array = definition.get("rows", [])
	if atlas == null or cell <= 0 or walk_frames <= 1 or rows.size() != 4 or \
			atlas.get_width() < cell * (walk_frames + 1) or atlas.get_height() < cell * rows.size():
		return false
	var frames := SpriteFrames.new()
	frames.remove_animation("default")
	for row in range(rows.size()):
		var direction: String = rows[row]
		if direction not in ["down", "up", "left", "right"] or frames.has_animation("idle_" + direction):
			return false
		var idle := "idle_" + direction
		var walk := "walk_" + direction
		frames.add_animation(idle)
		frames.add_animation(walk)
		frames.set_animation_speed(walk, float(definition.get("walk_fps", 10)))
		frames.set_animation_loop(walk, true)
		for column in range(walk_frames + 1):
			var tile := AtlasTexture.new()
			tile.atlas = atlas
			tile.region = Rect2(column * cell, row * cell, cell, cell)
			tile.filter_clip = true
			frames.add_frame(idle if column == 0 else walk, tile)
	sprite_frames = frames
	cell_size = cell
	centered = false
	offset = -Vector2(cell * 0.5, float(definition.get("foot_y", cell)))
	reset_facing()
	return true

func reset_facing() -> void:
	facing = "down"
	update_motion(Vector2.ZERO, false)

func update_motion(velocity: Vector2, world_paused: bool) -> void:
	if sprite_frames == null:
		return
	if world_paused:
		pause()
		return
	var moving := velocity.length_squared() > movement_threshold * movement_threshold
	if moving:
		var horizontally := "right" if velocity.x > 0 else "left"
		var vertically := "down" if velocity.y > 0 else "up"
		var x := absf(velocity.x)
		var y := absf(velocity.y)
		if absf(x - y) > maxf(x, y) * direction_hysteresis or facing not in [horizontally, vertically]:
			facing = horizontally if x > y else vertically
	var next := ("walk_" if moving else "idle_") + facing
	if not sprite_frames.has_animation(next):
		next = "idle_" + facing
	if sprite_frames.has_animation(next) and (animation != next or not is_playing()):
		play(next)
