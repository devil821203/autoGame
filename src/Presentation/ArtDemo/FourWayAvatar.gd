extends AnimatedSprite2D

var facing := "down"
var movement_threshold := 4.0
var direction_hysteresis := 0.10
var cell_size := 1

func configure_appearance(appearance_id: String) -> bool:
	var catalog: Variant = JSON.parse_string(FileAccess.get_file_as_string("res://ArtDemo/appearances.json"))
	if not catalog is Dictionary:
		return false
	for entry in catalog.get("appearances", []):
		if entry.get("id", "") == appearance_id:
			var definition: Dictionary = entry.get("animation", {})
			var path: String = definition.get("atlas", "")
			return not path.is_empty() and ResourceLoader.exists(path, "Texture2D") and configure(load(path) as Texture2D, definition)
	return false

func configure(atlas: Texture2D, definition: Dictionary) -> bool:
	stop()
	sprite_frames = null
	var cell := int(definition.get("cell", 0))
	var walk_frames := int(definition.get("walk_frames", 0))
	var rows: Variant = definition.get("rows", [])
	var fps := float(definition.get("walk_fps", 10))
	var foot_y := float(definition.get("foot_y", cell))
	if atlas == null or cell <= 0 or walk_frames <= 1 or not rows is Array or rows.size() != 4 or \
			not is_finite(fps) or fps <= 0 or not is_finite(foot_y) or foot_y < 0 or foot_y > cell or \
			atlas.get_width() < cell * (walk_frames + 1) or atlas.get_height() < cell * rows.size():
		return false
	var seen := {}
	for direction in rows:
		if not direction is String or direction not in ["down", "up", "left", "right"] or seen.has(direction):
			return false
		seen[direction] = true
	var layouts: Dictionary = atlas.get_meta(&"cultivation_four_way_frames", {})
	var key := [cell, walk_frames, fps, rows.duplicate()]
	var existing: WeakRef = layouts.get(key)
	var frames: SpriteFrames = existing.get_ref() if existing else null
	if frames == null:
		frames = build_frames(atlas, cell, walk_frames, fps, rows)
		layouts[key] = weakref(frames)
		atlas.set_meta(&"cultivation_four_way_frames", layouts)
	sprite_frames = frames
	cell_size = cell
	centered = false
	offset = -Vector2(cell * 0.5, foot_y)
	reset_facing()
	return true

func build_frames(atlas: Texture2D, cell: int, walk_frames: int, fps: float, rows: Array) -> SpriteFrames:
	var frames := SpriteFrames.new()
	frames.remove_animation("default")
	for row in range(rows.size()):
		var direction: String = rows[row]
		var idle: String = "idle_" + direction
		var walk: String = "walk_" + direction
		frames.add_animation(idle)
		frames.add_animation(walk)
		frames.set_animation_speed(walk, fps)
		frames.set_animation_loop(walk, true)
		for column in range(walk_frames + 1):
			var tile := AtlasTexture.new()
			tile.atlas = atlas
			tile.region = Rect2(column * cell, row * cell, cell, cell)
			tile.filter_clip = true
			frames.add_frame(idle if column == 0 else walk, tile)
	return frames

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
