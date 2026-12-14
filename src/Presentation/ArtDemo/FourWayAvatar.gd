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
	var activity: Variant = definition.get("activities")
	var activity_path := str(activity.get("atlas", "")) if activity is Dictionary else ""
	var configured_poses: Variant = activity.get("poses") if activity is Dictionary else null
	var poses: Array = configured_poses if configured_poses is Array else []
	var key := [cell, walk_frames, fps, rows.duplicate(), activity_path, poses.duplicate()]
	var existing: WeakRef = layouts.get(key)
	var frames: SpriteFrames = existing.get_ref() if existing else null
	if frames == null:
		frames = build_frames(atlas, cell, walk_frames, fps, rows)
		append_activities(frames, activity_path, poses, cell)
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

func append_activities(frames: SpriteFrames, path: String, poses: Array, cell: int) -> void:
	if path.is_empty() or poses.is_empty() or not ResourceLoader.exists(path, "Texture2D"):
		return
	var atlas := load(path) as Texture2D
	const COLUMNS := 3
	if atlas == null or atlas.get_width() != COLUMNS * cell or atlas.get_height() < ceili(float(poses.size()) / COLUMNS) * cell:
		return
	for index in poses.size():
		var activity: Variant = poses[index]
		if not activity is String or activity.is_empty():
			continue
		var pose := StringName("activity_" + activity)
		if not frames.has_animation(pose):
			frames.add_animation(pose)
		else:
			# A repeated pose in the atlas adds another frame to the same work cycle.
			frames.set_animation_speed(pose, 2.0 if activity in ["rest", "cultivate"] else 4.0)
			frames.set_animation_loop(pose, true)
		var tile := AtlasTexture.new()
		tile.atlas = atlas
		@warning_ignore("integer_division")
		tile.region = Rect2((index % COLUMNS) * cell, (index / COLUMNS) * cell, cell, cell)
		tile.filter_clip = true
		frames.add_frame(pose, tile)

func update_activity(activity: String, world_paused: bool) -> void:
	if sprite_frames == null:
		return
	var next := "activity_" + activity
	var has_activity := not activity.is_empty() and sprite_frames.has_animation(next)
	if not has_activity:
		next = "idle_" + facing
	flip_h = has_activity and facing == "left"
	if animation != next or not world_paused and not is_playing():
		play(next)
	if world_paused:
		pause()

func reset_facing() -> void:
	facing = "down"
	update_motion(Vector2.ZERO, false)

func update_motion(velocity: Vector2, world_paused: bool) -> void:
	if sprite_frames == null:
		return
	if world_paused:
		pause()
		return
	flip_h = false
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
