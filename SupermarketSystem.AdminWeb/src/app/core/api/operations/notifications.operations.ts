/** ApiController.Notifications */
export enum NotificationsOperation {
  List = '',
  Summary = 'summary',
  MarkRead = '{id}/read',
  MarkManyRead = 'read',
  MarkAllRead = 'read-all'
}
